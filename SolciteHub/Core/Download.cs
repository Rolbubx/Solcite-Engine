namespace SolciteHub.Core;

/// <summary>The Hub's downloads.</summary>
internal static class Download
{
    public static readonly HttpClient Http = CreateClient();

    /// <summary>Downloads one file. <paramref name="size"/> is for the progress, when the server does not give it.</summary>
    public static async Task FileAsync(string url, string file, IProgress<double>? progress, CancellationToken cancel, long size = 0)
    {
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel);
        response.EnsureSuccessStatusCode();
        long total = response.Content.Headers.ContentLength ?? size;
        await using var input = await response.Content.ReadAsStreamAsync(cancel);
        await using var output = File.Create(file);
        var buffer = new byte[81920];
        long done = 0;
        int read, lastPercent = -1;
        while ((read = await input.ReadAsync(buffer, cancel)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, read), cancel);
            done += read;
            if (total <= 0 || (int)(100 * done / total) is var percent && percent == lastPercent) continue;
            lastPercent = percent;
            progress?.Report((double)done / total);
        }
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SolciteHub");
        return client;
    }
}
