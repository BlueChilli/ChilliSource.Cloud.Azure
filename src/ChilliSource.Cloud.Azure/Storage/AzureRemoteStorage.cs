using Azure;
using Azure.Storage;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Sas;
using ChilliSource.Cloud.Core;
using ChilliSource.Core.Extensions;
using System;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace ChilliSource.Cloud.Azure
{
    /// <summary>
    /// IRemoteStorage implementation for Azure Blob Storage.
    /// </summary>
    public class AzureRemoteStorage : IRemoteStorage
    {
        private readonly BlobContainerClient _storageContainer;

        /// <summary>
        /// Creates a storage client for the container in <paramref name="azureConfig"/>, authenticating with the account's
        /// shared key against https://{AccountName}.blob.core.windows.net. An empty container name means the root container ($root).
        /// The container is not created: it has to exist already.
        /// </summary>
        public AzureRemoteStorage(AzureStorageConfiguration azureConfig)
        {
            if (azureConfig == null)
                throw new ArgumentNullException("azureConfig is required.");

            var credential = new StorageSharedKeyCredential(azureConfig.AccountName, azureConfig.AccountKey);
            var serviceClient = new BlobServiceClient(GetServiceUri(azureConfig.AccountName), credential);

            _storageContainer = serviceClient.GetBlobContainerClient(GetContainerName(azureConfig.Container));
        }

        internal AzureRemoteStorage(BlobContainerClient container)
        {
            _storageContainer = container;
        }

        internal static Uri GetServiceUri(string accountName)
        {
            return new Uri($"https://{accountName}.blob.core.windows.net");
        }

        internal static string GetContainerName(string container)
        {
            return String.IsNullOrWhiteSpace(container) ? BlobContainerClient.RootBlobContainerName : container;
        }

        /// <summary>
        /// Uploads <paramref name="stream"/> with the given content type. See <see cref="SaveAsync(Stream, FileStorageMetadataInfo, CancellationToken)"/>.
        /// </summary>
        public async Task SaveAsync(Stream stream, string fileName, string contentType, CancellationToken cancellationToken)
        {
            await SaveAsync(stream, new FileStorageMetadataInfo()
            {
                FileName = fileName,
                ContentType = contentType
            }, cancellationToken);
        }

        /// <summary>
        /// Uploads <paramref name="stream"/> from its current position as a block blob, replacing any existing blob of that name.
        /// </summary>
        public async Task SaveAsync(Stream stream, FileStorageMetadataInfo metadata, CancellationToken cancellationToken)
        {
            var blob = _storageContainer.GetBlobClient(metadata.FileName);
            var options = new BlobUploadOptions()
            {
                HttpHeaders = CreateHttpHeaders(metadata)
            };

            await blob.UploadAsync(stream, options, cancellationToken)
                  .IgnoreContext();
        }

        internal static BlobHttpHeaders CreateHttpHeaders(FileStorageMetadataInfo metadata)
        {
            return new BlobHttpHeaders()
            {
                CacheControl = NullIfEmpty(metadata.CacheControl),
                ContentDisposition = NullIfEmpty(metadata.ContentDisposition),
                ContentEncoding = NullIfEmpty(metadata.ContentEncoding),
                ContentType = NullIfEmpty(metadata.ContentType)
            };
        }

        private static string NullIfEmpty(string value)
        {
            return String.IsNullOrEmpty(value) ? null : value;
        }

        /// <summary>
        /// Deletes the blob. A blob that doesn't exist is ignored; a container that doesn't exist throws.
        /// </summary>
        public async Task DeleteAsync(string fileToDelete, CancellationToken cancellationToken)
        {
            var blob = _storageContainer.GetBlobClient(fileToDelete);

            try
            {
                await blob.DeleteAsync(DeleteSnapshotsOption.None, conditions: null, cancellationToken)
                      .IgnoreContext();
            }
            catch (RequestFailedException ex) when (IsBlobNotFound(ex))
            {
                // Same as the legacy SDK's DeleteIfExists: only a missing blob counts as "already deleted".
            }
        }

        internal static bool IsBlobNotFound(RequestFailedException ex)
        {
            return ex.Status == (int)HttpStatusCode.NotFound
                && (String.IsNullOrEmpty(ex.ErrorCode) || ex.ErrorCode == BlobErrorCode.BlobNotFound.ToString());
        }

        /// <summary>
        /// Opens the blob for reading. Throws <see cref="RequestFailedException"/> with status 404 when it doesn't exist.
        /// </summary>
        public async Task<FileStorageResponse> GetContentAsync(string fileName, CancellationToken cancellationToken)
        {
            var blob = _storageContainer.GetBlobClient(fileName);
            BlobProperties properties = await blob.GetPropertiesAsync(conditions: null, cancellationToken)
                                              .IgnoreContext();
            Stream blobStream = null;

            try
            {
                // Pin the reads to the version whose properties were just fetched, as the legacy read stream did.
                var readOptions = new BlobOpenReadOptions(allowModifications: true)
                {
                    Conditions = new BlobRequestConditions() { IfMatch = properties.ETag }
                };

                blobStream = await blob.OpenReadAsync(readOptions, cancellationToken)
                                   .IgnoreContext();

                var metadata = MapMetadata(blob.Name, properties);
                var readonlyStream = ReadOnlyStreamWrapper.Create(blobStream, (s) => s?.Dispose(), metadata.ContentLength);

                return FileStorageResponse.Create(metadata, readonlyStream);
            }
            catch
            {
                blobStream?.Dispose();
                throw;
            }
        }

        private static async Task<BlobProperties> GetPropertiesOrNullAsync(BlobClient blob, CancellationToken cancellationToken)
        {
            try
            {
                return await blob.GetPropertiesAsync(conditions: null, cancellationToken)
                             .IgnoreContext();
            }
            catch (RequestFailedException ex) when (ex.Status == (int)HttpStatusCode.NotFound)
            {
                return null;
            }
        }

        /// <summary>
        /// Returns false when the blob, or its container, doesn't exist.
        /// </summary>
        public async Task<bool> ExistsAsync(string fileName, CancellationToken cancellationToken)
        {
            var blob = _storageContainer.GetBlobClient(fileName);
            return (await GetPropertiesOrNullAsync(blob, cancellationToken).IgnoreContext()) != null;
        }

        internal static IFileStorageMetadataResponse MapMetadata(string fileName, BlobProperties properties)
        {
            return new FileStorageMetadataResponse()
            {
                FileName = fileName,
                CacheControl = properties.CacheControl,
                ContentDisposition = properties.ContentDisposition,
                ContentEncoding = properties.ContentEncoding,
                ContentLength = properties.ContentLength,
                ContentType = properties.ContentType,
                LastModifiedUtc = properties.LastModified.UtcDateTime
            };
        }

        /// <summary>
        /// Reads the blob's properties. Throws <see cref="RequestFailedException"/> with status 404 when it doesn't exist.
        /// </summary>
        public async Task<IFileStorageMetadataResponse> GetMetadataAsync(string fileName, CancellationToken cancellationToken)
        {
            var blob = _storageContainer.GetBlobClient(fileName);
            BlobProperties properties = await blob.GetPropertiesAsync(conditions: null, cancellationToken)
                                              .IgnoreContext();

            return MapMetadata(blob.Name, properties);
        }

        /// <summary>
        /// Returns a read-only SAS URL for the blob, signed with the account key and valid for <paramref name="expiresIn"/>.
        /// No request is made, so the blob doesn't have to exist.
        /// </summary>
        public string GetPreSignedUrl(string fileName, TimeSpan expiresIn)
        {
            var blob = _storageContainer.GetBlobClient(fileName);
            var sasBuilder = CreateReadSasBuilder(blob.BlobContainerName, blob.Name, blob.Uri, DateTimeOffset.UtcNow.Add(expiresIn));

            return blob.GenerateSasUri(sasBuilder).AbsoluteUri;
        }

        internal static BlobSasBuilder CreateReadSasBuilder(string containerName, string blobName, Uri blobUri, DateTimeOffset expiresOn)
        {
            var sasBuilder = new BlobSasBuilder()
            {
                BlobContainerName = containerName,
                BlobName = blobName,
                Resource = "b",
                ExpiresOn = expiresOn,
                // HTTPS only, unless the endpoint itself is plain HTTP (the Azurite emulator).
                Protocol = blobUri.Scheme == Uri.UriSchemeHttps ? SasProtocol.Https : SasProtocol.HttpsAndHttp
            };
            sasBuilder.SetPermissions(BlobSasPermissions.Read);

            return sasBuilder;
        }
    }
}
