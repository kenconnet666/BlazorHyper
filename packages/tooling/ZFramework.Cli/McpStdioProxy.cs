using System.Net.Http.Headers;

namespace ZFramework.Cli;

public sealed class McpStdioProxy(HttpClient httpClient)
{
    public async Task RunAsync(
        TextReader input,
        TextWriter output,
        Uri endpoint,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(endpoint);
        if (!endpoint.IsAbsoluteUri ||
            endpoint.Scheme is not ("http" or "https") ||
            !endpoint.IsLoopback)
        {
            throw new ArgumentException(
                "The STDIO MCP proxy requires an absolute loopback HTTP(S) endpoint.",
                nameof(endpoint));
        }

        string? message;
        while ((message = await input.ReadLineAsync(cancellationToken).ConfigureAwait(false)) is not null)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                continue;
            }

            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(message, System.Text.Encoding.UTF8, "application/json")
            };
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            using HttpResponseMessage response = await httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            if (response.StatusCode == System.Net.HttpStatusCode.Accepted)
            {
                continue;
            }
            response.EnsureSuccessStatusCode();

            string payload = await response.Content.ReadAsStringAsync(cancellationToken)
                .ConfigureAwait(false);
            if (response.Content.Headers.ContentType?.MediaType == "text/event-stream")
            {
                foreach (string line in payload.Split('\n'))
                {
                    if (line.StartsWith("data:", StringComparison.Ordinal))
                    {
                        await output.WriteLineAsync(line[5..].TrimStart())
                            .ConfigureAwait(false);
                    }
                }
            }
            else if (!string.IsNullOrWhiteSpace(payload))
            {
                await output.WriteLineAsync(payload).ConfigureAwait(false);
            }
            await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
