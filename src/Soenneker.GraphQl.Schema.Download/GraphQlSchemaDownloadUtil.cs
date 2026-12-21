using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Soenneker.Extensions.ValueTask;
using Soenneker.GraphQl.Schema.Download.Abstract;
using Soenneker.Utils.HttpClientCache.Abstract;
using Soenneker.Extensions.String;
using Soenneker.Extensions.Task;
using Soenneker.GraphQl.Schema.Download.Dtos;
using Soenneker.Utils.PooledStringBuilders;

namespace Soenneker.GraphQl.Schema.Download;

/// <inheritdoc cref="IGraphQlSchemaDownloadUtil" />
public sealed class GraphQlSchemaDownloadUtil : IGraphQlSchemaDownloadUtil
{
    private readonly IHttpClientCache _httpClientCache;

    public GraphQlSchemaDownloadUtil(IHttpClientCache httpClientCache)
    {
        _httpClientCache = httpClientCache;
    }

    public async ValueTask<string> Download(string endpoint, IReadOnlyDictionary<string, string>? headers = null, string? bearerToken = null,
        CancellationToken cancellationToken = default)
    {
        HttpClient cachedHttpClient = await _httpClientCache.Get(nameof(GraphQlSchemaDownloadUtil), cancellationToken)
                                                            .NoSync();

        return await DownloadInternal(cachedHttpClient, endpoint, headers, bearerToken, cancellationToken)
            .NoSync();
    }

    public ValueTask<string> Download(HttpClient httpClient, string endpoint, IReadOnlyDictionary<string, string>? headers = null, string? bearerToken = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(httpClient);

        return DownloadInternal(httpClient, endpoint, headers, bearerToken, cancellationToken);
    }

    private static async ValueTask<string> DownloadInternal(HttpClient httpClient, string endpoint, IReadOnlyDictionary<string, string>? headers,
        string? bearerToken, CancellationToken cancellationToken)
    {
        if (endpoint.IsNullOrWhiteSpace())
            throw new ArgumentException("A GraphQL endpoint is required.", nameof(endpoint));

        string json = await SendIntrospectionRequest(httpClient, endpoint, headers, bearerToken, IntrospectionPayload.CurrentBytes, cancellationToken)
            .NoSync();

        using (JsonDocument document = JsonDocument.Parse(json))
        {
            if (ValidateIntrospectionResponse(document.RootElement, allowLegacyRetry: true))
                return json;
        }

        json = await SendIntrospectionRequest(httpClient, endpoint, headers, bearerToken, IntrospectionPayload.LegacyBytes, cancellationToken)
            .NoSync();

        using JsonDocument legacyDocument = JsonDocument.Parse(json);
        ValidateIntrospectionResponse(legacyDocument.RootElement, allowLegacyRetry: false);

        return json;
    }

    private static async ValueTask<string> SendIntrospectionRequest(HttpClient httpClient, string endpoint, IReadOnlyDictionary<string, string>? headers,
        string? bearerToken, byte[] payload, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);

        request.Content = new ByteArrayContent(payload);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        if (bearerToken.HasContent())
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);

        if (headers is not null)
        {
            foreach ((string key, string value) in headers)
            {
                if (key.IsNullOrWhiteSpace())
                    continue;

                if (!request.Headers.TryAddWithoutValidation(key, value))
                    request.Content.Headers.TryAddWithoutValidation(key, value);
            }
        }

        using HttpResponseMessage response = await httpClient.SendAsync(request, cancellationToken)
                                                             .NoSync();
        response.EnsureSuccessStatusCode();

        string json = await response.Content.ReadAsStringAsync(cancellationToken)
                                    .NoSync();

        if (json.IsNullOrWhiteSpace())
            throw new InvalidOperationException("The GraphQL endpoint returned an empty response.");

        return json;
    }

    private static bool IsUnsupportedIsOneOfResponse(JsonElement errors)
    {
        foreach (JsonElement error in errors.EnumerateArray())
        {
            if (error.ValueKind != JsonValueKind.Object || !error.TryGetProperty("message"u8, out JsonElement message) ||
                message.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            string? value = message.GetString();

            if (value is not null && value.Contains("Cannot query field", StringComparison.OrdinalIgnoreCase) &&
                value.Contains("isOneOf", StringComparison.OrdinalIgnoreCase) && value.Contains("__Type", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ValidateIntrospectionResponse(JsonElement root, bool allowLegacyRetry)
    {
        if (root.TryGetProperty("errors"u8, out JsonElement errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0)
        {
            if (allowLegacyRetry && IsUnsupportedIsOneOfResponse(errors))
                return false;

            throw new InvalidOperationException($"The GraphQL endpoint returned introspection errors: {GetErrorMessage(errors)}");
        }

        if (!TryGetSchema(root, out _))
            throw new InvalidOperationException("The GraphQL response did not contain a valid introspection schema payload.");

        return true;
    }

    private static bool TryGetSchema(JsonElement root, out JsonElement schema)
    {
        if (root.ValueKind == JsonValueKind.Object)
        {
            if (root.TryGetProperty("data"u8, out JsonElement data) && data.ValueKind == JsonValueKind.Object && data.TryGetProperty("__schema"u8, out schema) &&
                IsSchema(schema))
            {
                return true;
            }

            if (root.TryGetProperty("__schema"u8, out schema) && IsSchema(schema))
                return true;

            if (IsSchema(root))
            {
                schema = root;
                return true;
            }
        }

        schema = default;
        return false;
    }

    private static bool IsSchema(JsonElement element) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty("types"u8, out JsonElement types) && types.ValueKind == JsonValueKind.Array;

    private static string GetErrorMessage(JsonElement errors)
    {
        using var builder = new PooledStringBuilder();

        foreach (JsonElement error in errors.EnumerateArray())
        {
            if (builder.Length > 0)
                builder.Append(" | ");

            if (error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message"u8, out JsonElement message) &&
                message.ValueKind == JsonValueKind.String)
            {
                builder.Append(message.GetString());
            }
            else
            {
                builder.Append(error.GetRawText());
            }
        }

        return builder.Length == 0 ? "Unknown GraphQL error." : builder.ToString();
    }
}
