using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using ChilliSource.Cloud.Core;
using Moq;
using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ChilliSource.Cloud.Azure.Tests
{
    /// <summary>
    /// Runs AzureRemoteStorage against a mocked BlobContainerClient: no storage account or emulator needed.
    /// </summary>
    public class CloudAzureTests
    {
        private const string FileName = "folder/testfile.txt";

        private readonly Mock<BlobContainerClient> _blobContainerMock;
        private readonly Mock<BlobClient> _blobItemMock;
        private readonly AzureRemoteStorage _azureStorageFixture;

        public CloudAzureTests()
        {
            _blobItemMock = new Mock<BlobClient>();
            _blobItemMock.SetupGet(x => x.Name).Returns(FileName);

            _blobContainerMock = new Mock<BlobContainerClient>();
            _blobContainerMock.Setup(x => x.GetBlobClient(FileName))
                .Returns(_blobItemMock.Object)
                .Verifiable();

            _azureStorageFixture = new AzureRemoteStorage(_blobContainerMock.Object);
        }

        private static BlobProperties CreateProperties(long contentLength = 19, ETag eTag = default)
        {
            return BlobsModelFactory.BlobProperties(
                lastModified: new DateTimeOffset(2026, 3, 4, 15, 6, 7, TimeSpan.FromHours(11)),
                contentLength: contentLength,
                contentType: "text/plain",
                contentEncoding: "gzip",
                cacheControl: "max-age=60",
                contentDisposition: "attachment; filename=testfile.txt",
                eTag: eTag);
        }

        private void SetupProperties(BlobProperties properties)
        {
            _blobItemMock.Setup(x => x.GetPropertiesAsync(It.IsAny<BlobRequestConditions>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(Response.FromValue(properties, Mock.Of<Response>()))
                .Verifiable();
        }

        private void SetupPropertiesThrows(RequestFailedException ex)
        {
            _blobItemMock.Setup(x => x.GetPropertiesAsync(It.IsAny<BlobRequestConditions>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(ex)
                .Verifiable();
        }

        [Fact]
        public async Task SaveAsync_ShouldSaveFile()
        {
            var fakePackageFile = new MemoryStream();
            BlobUploadOptions options = null;

            _blobItemMock.Setup(x => x.UploadAsync(fakePackageFile, It.IsAny<BlobUploadOptions>(), It.IsAny<CancellationToken>()))
                .Callback<Stream, BlobUploadOptions, CancellationToken>((s, o, c) => options = o)
                .ReturnsAsync((Response<BlobContentInfo>)null)
                .Verifiable();

            await _azureStorageFixture.SaveAsync(fakePackageFile, FileName, "text/plain", default(CancellationToken));

            _blobItemMock.Verify();
            _blobContainerMock.Verify();
            Assert.Equal("text/plain", options.HttpHeaders.ContentType);
            Assert.Null(options.HttpHeaders.CacheControl);
            Assert.Null(options.HttpHeaders.ContentEncoding);
            Assert.Null(options.HttpHeaders.ContentDisposition);
            // No conditions, so an existing blob is overwritten, as UploadFromStream did.
            Assert.Null(options.Conditions);
        }

        [Fact]
        public async Task SaveAsync_WithMetadata_ShouldSetAllHeaders()
        {
            BlobUploadOptions options = null;

            _blobItemMock.Setup(x => x.UploadAsync(It.IsAny<Stream>(), It.IsAny<BlobUploadOptions>(), It.IsAny<CancellationToken>()))
                .Callback<Stream, BlobUploadOptions, CancellationToken>((s, o, c) => options = o)
                .ReturnsAsync((Response<BlobContentInfo>)null);

            await _azureStorageFixture.SaveAsync(new MemoryStream(), new FileStorageMetadataInfo()
            {
                FileName = FileName,
                ContentType = "image/png",
                CacheControl = "max-age=3600",
                ContentEncoding = "gzip",
                ContentDisposition = "inline"
            }, default(CancellationToken));

            Assert.Equal("image/png", options.HttpHeaders.ContentType);
            Assert.Equal("max-age=3600", options.HttpHeaders.CacheControl);
            Assert.Equal("gzip", options.HttpHeaders.ContentEncoding);
            Assert.Equal("inline", options.HttpHeaders.ContentDisposition);
        }

        [Fact]
        public void CreateHttpHeaders_ShouldLeaveEmptyValuesUnset()
        {
            var headers = AzureRemoteStorage.CreateHttpHeaders(new FileStorageMetadataInfo()
            {
                FileName = FileName,
                ContentType = "",
                CacheControl = "",
                ContentEncoding = null,
                ContentDisposition = ""
            });

            Assert.Null(headers.ContentType);
            Assert.Null(headers.CacheControl);
            Assert.Null(headers.ContentEncoding);
            Assert.Null(headers.ContentDisposition);
        }

        [Fact]
        public async Task DeleteAsync_ShouldDeleteFile()
        {
            _blobItemMock.Setup(x => x.DeleteAsync(DeleteSnapshotsOption.None, null, It.IsAny<CancellationToken>()))
                .ReturnsAsync(Mock.Of<Response>())
                .Verifiable();

            await _azureStorageFixture.DeleteAsync(FileName, default(CancellationToken));

            _blobItemMock.Verify();
            _blobContainerMock.Verify();
        }

        [Fact]
        public async Task DeleteAsync_ShouldIgnoreMissingBlob()
        {
            _blobItemMock.Setup(x => x.DeleteAsync(It.IsAny<DeleteSnapshotsOption>(), It.IsAny<BlobRequestConditions>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new RequestFailedException(404, "The specified blob does not exist.", "BlobNotFound", null));

            await _azureStorageFixture.DeleteAsync(FileName, default(CancellationToken));
        }

        [Fact]
        public async Task DeleteAsync_ShouldThrowWhenContainerIsMissing()
        {
            _blobItemMock.Setup(x => x.DeleteAsync(It.IsAny<DeleteSnapshotsOption>(), It.IsAny<BlobRequestConditions>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new RequestFailedException(404, "The specified container does not exist.", "ContainerNotFound", null));

            var ex = await Assert.ThrowsAsync<RequestFailedException>(() => _azureStorageFixture.DeleteAsync(FileName, default(CancellationToken)));
            Assert.Equal("ContainerNotFound", ex.ErrorCode);
        }

        [Theory]
        [InlineData(404, "BlobNotFound", true)]
        [InlineData(404, null, true)]
        [InlineData(404, "ContainerNotFound", false)]
        [InlineData(403, "AuthorizationFailure", false)]
        public void IsBlobNotFound_ShouldOnlyMatchMissingBlob(int status, string errorCode, bool expected)
        {
            var ex = new RequestFailedException(status, "error", errorCode, null);

            Assert.Equal(expected, AzureRemoteStorage.IsBlobNotFound(ex));
        }

        [Fact]
        public async Task GetContentAsync_ShouldReturnFile()
        {
            const string Text = "this is a test file";
            var eTag = new ETag("\"0x8DC0000000000001\"");
            SetupProperties(CreateProperties(Text.Length, eTag));

            BlobOpenReadOptions readOptions = null;
            _blobItemMock.Setup(x => x.OpenReadAsync(It.IsAny<BlobOpenReadOptions>(), It.IsAny<CancellationToken>()))
                .Callback<BlobOpenReadOptions, CancellationToken>((o, c) => readOptions = o)
                .ReturnsAsync(new MemoryStream(Encoding.UTF8.GetBytes(Text)))
                .Verifiable();

            var response = await _azureStorageFixture.GetContentAsync(FileName, default(CancellationToken));

            _blobItemMock.Verify();
            _blobContainerMock.Verify();
            Assert.Equal(FileName, response.FileName);
            Assert.Equal(Text.Length, response.ContentLength);
            Assert.Equal("text/plain", response.ContentType);
            Assert.Equal("gzip", response.ContentEncoding);
            Assert.Equal("max-age=60", response.CacheControl);
            Assert.Equal("attachment; filename=testfile.txt", response.ContentDisposition);
            Assert.Equal(new DateTime(2026, 3, 4, 4, 6, 7, DateTimeKind.Utc), response.LastModifiedUtc);
            Assert.Equal(eTag, readOptions.Conditions.IfMatch);

            using (var reader = new StreamReader(response.Stream))
            {
                Assert.Equal(Text, await reader.ReadToEndAsync());
            }
        }

        [Fact]
        public async Task GetContentAsync_ShouldThrowIfFileDoesNotExist()
        {
            SetupPropertiesThrows(new RequestFailedException(404, "The specified blob does not exist.", "BlobNotFound", null));

            var ex = await Assert.ThrowsAsync<RequestFailedException>(() => _azureStorageFixture.GetContentAsync(FileName, default(CancellationToken)));

            Assert.Equal(404, ex.Status);
            _blobItemMock.Verify(x => x.OpenReadAsync(It.IsAny<BlobOpenReadOptions>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task ExistsAsync_ShouldReturnTrueIfFileExists()
        {
            SetupProperties(CreateProperties());

            var exists = await _azureStorageFixture.ExistsAsync(FileName, default(CancellationToken));

            _blobContainerMock.Verify();
            _blobItemMock.Verify();
            Assert.True(exists);
        }

        [Theory]
        [InlineData("BlobNotFound")]
        [InlineData("ContainerNotFound")]
        [InlineData(null)]
        public async Task ExistsAsync_ShouldReturnFalseIfFileDoesNotExist(string errorCode)
        {
            SetupPropertiesThrows(new RequestFailedException(404, "not found", errorCode, null));

            var exists = await _azureStorageFixture.ExistsAsync(FileName, default(CancellationToken));

            _blobContainerMock.Verify();
            Assert.False(exists);
        }

        [Fact]
        public async Task ExistsAsync_ShouldThrowOnOtherErrors()
        {
            SetupPropertiesThrows(new RequestFailedException(403, "forbidden", "AuthorizationFailure", null));

            await Assert.ThrowsAsync<RequestFailedException>(() => _azureStorageFixture.ExistsAsync(FileName, default(CancellationToken)));
        }

        [Fact]
        public async Task GetMetadataAsync_ShouldMapProperties()
        {
            SetupProperties(CreateProperties(1234));

            var metadata = await _azureStorageFixture.GetMetadataAsync(FileName, default(CancellationToken));

            Assert.Equal(FileName, metadata.FileName);
            Assert.Equal(1234, metadata.ContentLength);
            Assert.Equal("text/plain", metadata.ContentType);
            Assert.Equal("gzip", metadata.ContentEncoding);
            Assert.Equal("max-age=60", metadata.CacheControl);
            Assert.Equal("attachment; filename=testfile.txt", metadata.ContentDisposition);
            Assert.Equal(new DateTime(2026, 3, 4, 4, 6, 7, DateTimeKind.Utc), metadata.LastModifiedUtc);
            Assert.Equal(DateTimeKind.Utc, metadata.LastModifiedUtc.Kind);
        }

        [Fact]
        public async Task GetMetadataAsync_ShouldThrowIfFileDoesNotExist()
        {
            SetupPropertiesThrows(new RequestFailedException(404, "The specified blob does not exist.", "BlobNotFound", null));

            var ex = await Assert.ThrowsAsync<RequestFailedException>(() => _azureStorageFixture.GetMetadataAsync(FileName, default(CancellationToken)));

            Assert.Equal(404, ex.Status);
        }
    }
}
