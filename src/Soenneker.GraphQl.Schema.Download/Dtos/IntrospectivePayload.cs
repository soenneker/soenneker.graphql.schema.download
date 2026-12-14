using System.Text.Json;
using System.Text.Json.Serialization;

namespace Soenneker.GraphQl.Schema.Download.Dtos;

internal sealed record IntrospectionPayload(
    [property: JsonPropertyName("query")] string Query,
    [property: JsonPropertyName("operationName")]
    string OperationName)
{
    internal static readonly byte[] CurrentBytes = Serialize(GraphQlSchemaDownloadConstants.IntrospectionQuery);
    internal static readonly byte[] LegacyBytes = Serialize(GraphQlSchemaDownloadConstants.LegacyIntrospectionQuery);

    private static byte[] Serialize(string query) =>
        JsonSerializer.SerializeToUtf8Bytes(new IntrospectionPayload(query, "IntrospectionQuery"), LibraryJsonContext.Default.IntrospectionPayload);
}
