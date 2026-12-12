using Azure;
using Azure.Storage.Blobs;
using ChilliSource.Cloud.Core;
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ChilliSource.Cloud.Azure.Tests;

/// <summary>
/// Runs only when an Azurite blob emulator is listening on its default port; skipped otherwise.
/// Start one with e.g. <c>azurite-blob --skipApiVersionCheck</c> or the mcr.microsoft.com/azure-storage/azurite image.
/// </summary>
public sealed class AzuriteFactAttribute : FactAttribute
{
    private static readonly Lazy<bool> IsAzuriteRunning = new Lazy<bool>(() =>
    {
        try
        {
            using (var client = new TcpClient())
            {
                return client.ConnectAsync("127.0.0.1", 10000).Wait(TimeSpan.FromMilliseconds(500)) && client.Connected;
            }
        }
        catch
        {
            return false;
        }
    });

    public AzuriteFactAttribute()
    {
        if (!IsAzuriteRunning.Value)
        {
            Skip = "Needs real blob storage: no Azurite blob emulator is listening on 127.0.0.1:10000.";
        }
    }
}

public class AzuriteIntegrationTests : IAsyncLifetime
{
    private const string ConnectionString = "UseDevelopmentStorage=true";

    private readonly BlobContainerClient _container =
        new BlobServiceClient(ConnectionString).GetBlobContainerClient("chillisource-azure-tests-" + Guid.NewGuid().ToString("N"));

    private AzureRemoteStorage Storage => new AzureRemoteStorage(_container);

    public async Task InitializeAsync()
    {
        if (new AzuriteFactAttribute().Skip == null)
        {
            // The library never creates its container, so the tests do.
            await _container.CreateIfNotExistsAsync();
        }
    }

    public async Task DisposeAsync()
    {
        if (new AzuriteFactAttribute().Skip == null)
        {
            await _container.DeleteIfExistsAsync();
        }
    }

    [AzuriteFact]
    public async Task SaveGetDelete_RoundTrip()
    {
        const string Text = "hello from azurite";
        var storage = Storage;

        await storage.SaveAsync(new MemoryStream(Encoding.UTF8.GetBytes(Text)), new FileStorageMetadataInfo()
        {
            FileName = "folder/hello.txt",
            ContentType = "text/plain",
            CacheControl = "max-age=60",
            ContentDisposition = "inline"
        }, CancellationToken.None);

        Assert.True(await storage.ExistsAsync("folder/hello.txt", CancellationToken.None));

        var metadata = await storage.GetMetadataAsync("folder/hello.txt", CancellationToken.None);
        Assert.Equal("folder/hello.txt", metadata.FileName);
        Assert.Equal(Text.Length, metadata.ContentLength);
        Assert.Equal("text/plain", metadata.ContentType);
        Assert.Equal("max-age=60", metadata.CacheControl);
        Assert.Equal("inline", metadata.ContentDisposition);

        var content = await storage.GetContentAsync("folder/hello.txt", CancellationToken.None);
        Assert.Equal(Text.Length, content.ContentLength);
        using (var reader = new StreamReader(content.Stream))
        {
            Assert.Equal(Text, await reader.ReadToEndAsync());
        }

        await storage.DeleteAsync("folder/hello.txt", CancellationToken.None);
        Assert.False(await storage.ExistsAsync("folder/hello.txt", CancellationToken.None));

        // Deleting again is a no-op.
        await storage.DeleteAsync("folder/hello.txt", CancellationToken.None);
    }

    [AzuriteFact]
    public async Task SaveAsync_ShouldOverwrite()
    {
        var storage = Storage;

        await storage.SaveAsync(new MemoryStream(Encoding.UTF8.GetBytes("first")), "a.txt", "text/plain", CancellationToken.None);
        await storage.SaveAsync(new MemoryStream(Encoding.UTF8.GetBytes("second!")), "a.txt", null, CancellationToken.None);

        var metadata = await storage.GetMetadataAsync("a.txt", CancellationToken.None);
        Assert.Equal(7, metadata.ContentLength);
    }

    [AzuriteFact]
    public async Task MissingBlob_ShouldBeReportedAsBefore()
    {
        var storage = Storage;

        Assert.False(await storage.ExistsAsync("missing.txt", CancellationToken.None));

        var ex = await Assert.ThrowsAsync<RequestFailedException>(() => storage.GetContentAsync("missing.txt", CancellationToken.None));
        Assert.Equal(404, ex.Status);

        await storage.DeleteAsync("missing.txt", CancellationToken.None);
    }

    [AzuriteFact]
    public async Task GetPreSignedUrl_ShouldAllowAnonymousRead()
    {
        var storage = Storage;
        await storage.SaveAsync(new MemoryStream(Encoding.UTF8.GetBytes("signed")), "signed.txt", "text/plain", CancellationToken.None);

        var url = storage.GetPreSignedUrl("signed.txt", TimeSpan.FromMinutes(5));

        using (var http = new HttpClient())
        {
            var response = await http.GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("signed", await response.Content.ReadAsStringAsync());

            var unsigned = await http.GetAsync(url.Substring(0, url.IndexOf('?')));
            Assert.NotEqual(HttpStatusCode.OK, unsigned.StatusCode);
        }
    }
}
