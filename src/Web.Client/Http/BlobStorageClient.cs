using System.Net.Http.Headers;

namespace Web.Client.Http;

public class BlobStorageClient(HttpClient httpClient)
{
    public async Task Upload(
        Uri uploadUrl,
        byte[] fileBytes,
        string contentType,
        CancellationToken cancellationToken = default)
    {
        using var blobRequest = new HttpRequestMessage(HttpMethod.Put, uploadUrl);
        blobRequest.Content = new ByteArrayContent(fileBytes);
        blobRequest.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        blobRequest.Headers.Add("x-ms-blob-type", "BlockBlob");

        using var blobResponse = await httpClient.SendAsync(
            blobRequest,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);

        blobResponse.EnsureSuccessStatusCode();
    }

    public async Task<(byte[] Bytes, string ContentType)> Download(
        Uri downloadUrl,
        CancellationToken cancellationToken = default)
    {
        using var blobResponse = await httpClient.GetAsync(
            downloadUrl,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);

        blobResponse.EnsureSuccessStatusCode();

        var bytes = await blobResponse.Content.ReadAsByteArrayAsync(cancellationToken);
        var contentType = blobResponse.Content.Headers.ContentType?.MediaType
            ?? "application/octet-stream";

        return (bytes, contentType);
    }
}
