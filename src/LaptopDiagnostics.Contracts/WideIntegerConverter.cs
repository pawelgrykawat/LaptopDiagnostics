using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LaptopDiagnostics.Contracts;

// Decimal strings avoid precision loss in clients that parse JSON numbers as Double or Decimal.
public sealed class WideIntegerConverter<T> : JsonConverter<T> where T : struct, IBinaryInteger<T>
{
    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String &&
            T.TryParse(reader.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var value))
            return value;
        throw new JsonException($"Invalid {typeof(T).Name}.");
    }

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString(null, CultureInfo.InvariantCulture));
}
