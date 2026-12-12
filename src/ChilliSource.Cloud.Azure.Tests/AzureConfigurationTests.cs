using Azure.Storage;
using Azure.Storage.Sas;
using System;
using System.Web;
using Xunit;

namespace ChilliSource.Cloud.Azure.Tests;

/// <summary>
/// Endpoint, container and SAS construction. All of it is computed locally: nothing here talks to Azure.
/// </summary>
public class AzureConfigurationTests
{
    private const string AccountName = "myaccount";
    // Any base64 value works as a key for signing locally; this one is the Azurite well-known key.
    private const string AccountKey = "Eby8vdM02xNOcqFlqUwJPLlmEtlCDXJ1OUzFT50uSRZ6IFsuFq2UVErCz4I6tq/K1SZFPTOtr/KBHBeksoGMGw==";

    private static AzureRemoteStorage CreateStorage(string container)
    {
        return new AzureRemoteStorage(new AzureStorageConfiguration()
        {
            AccountName = AccountName,
            AccountKey = AccountKey,
            Container = container
        });
    }

    [Fact]
    public void Constructor_ShouldRequireConfiguration()
    {
        Assert.Throws<ArgumentNullException>(() => new AzureRemoteStorage((AzureStorageConfiguration)null));
    }

    [Fact]
    public void GetServiceUri_ShouldUseAccountBlobEndpointOverHttps()
    {
        Assert.Equal(new Uri("https://myaccount.blob.core.windows.net/"), AzureRemoteStorage.GetServiceUri(AccountName));
    }

    [Theory]
    [InlineData(null, "$root")]
    [InlineData("", "$root")]
    [InlineData("   ", "$root")]
    [InlineData("files", "files")]
    public void GetContainerName_ShouldFallBackToRootContainer(string container, string expected)
    {
        Assert.Equal(expected, AzureRemoteStorage.GetContainerName(container));
    }

    [Fact]
    public void GetPreSignedUrl_ShouldReturnReadOnlySasForBlob()
    {
        var before = DateTimeOffset.UtcNow;
        var url = new Uri(CreateStorage("files").GetPreSignedUrl("folder/sub dir/photo 1.jpg", TimeSpan.FromMinutes(30)));
        var after = DateTimeOffset.UtcNow;

        Assert.Equal("https", url.Scheme);
        Assert.Equal("myaccount.blob.core.windows.net", url.Host);
        Assert.Equal("/files/folder/sub%20dir/photo%201.jpg", url.AbsolutePath);

        var query = HttpUtility.ParseQueryString(url.Query);
        Assert.Equal("r", query["sp"]);
        Assert.Equal("b", query["sr"]);
        Assert.Equal("https", query["spr"]);
        Assert.Null(query["st"]);
        Assert.False(String.IsNullOrEmpty(query["sv"]));

        // The SAS format carries whole seconds only.
        var expiresOn = DateTimeOffset.Parse(query["se"]);
        Assert.InRange(expiresOn, before.AddMinutes(30).AddSeconds(-1), after.AddMinutes(30));

        // The signature is the one the account key produces for exactly these parameters.
        var expected = new BlobSasBuilder()
        {
            BlobContainerName = "files",
            BlobName = "folder/sub dir/photo 1.jpg",
            Resource = "b",
            ExpiresOn = expiresOn,
            Protocol = SasProtocol.Https,
            Version = query["sv"]
        };
        expected.SetPermissions(BlobSasPermissions.Read);
        var expectedSignature = expected.ToSasQueryParameters(new StorageSharedKeyCredential(AccountName, AccountKey)).Signature;

        Assert.Equal(expectedSignature, query["sig"]);
    }

    [Fact]
    public void GetPreSignedUrl_ShouldUseRootContainerWhenNoContainerIsConfigured()
    {
        var url = new Uri(CreateStorage(null).GetPreSignedUrl("photo.jpg", TimeSpan.FromHours(1)));

        Assert.Equal("/$root/photo.jpg", url.AbsolutePath);
    }

    [Theory]
    [InlineData("https://myaccount.blob.core.windows.net/files/a.txt", SasProtocol.Https)]
    [InlineData("http://127.0.0.1:10000/devstoreaccount1/files/a.txt", SasProtocol.HttpsAndHttp)]
    public void CreateReadSasBuilder_ShouldOnlyAllowHttpForHttpEndpoints(string blobUri, SasProtocol expected)
    {
        var expiresOn = new DateTimeOffset(2030, 1, 2, 3, 4, 5, TimeSpan.Zero);

        var builder = AzureRemoteStorage.CreateReadSasBuilder("files", "a.txt", new Uri(blobUri), expiresOn);

        Assert.Equal(expected, builder.Protocol);
        Assert.Equal("files", builder.BlobContainerName);
        Assert.Equal("a.txt", builder.BlobName);
        Assert.Equal("b", builder.Resource);
        Assert.Equal("r", builder.Permissions);
        Assert.Equal(expiresOn, builder.ExpiresOn);
        Assert.Equal(default(DateTimeOffset), builder.StartsOn);
    }
}
