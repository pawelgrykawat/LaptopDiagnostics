using System.Globalization;
using LaptopDiagnostics.Contracts;

namespace LaptopDiagnostics.Agent.Core;

public readonly record struct CimProperty(object? Value, string? ErrorMessage = null, Exception? Error = null);

public sealed class CimRow(IReadOnlyDictionary<string, CimProperty> properties)
{
    public IReadOnlyDictionary<string, CimProperty> Properties => properties;
    internal string? ErrorMessage { get; init; }
    internal Exception? Error { get; init; }
    internal bool MissingInstance { get; init; }
    internal bool Unmatched { get; init; }

    public static CimRow Capture(IReadOnlyList<string> names, Func<string, object?> read, CancellationToken token)
    {
        var properties = new Dictionary<string, CimProperty>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in names)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                properties.Add(name, new(read(name)));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                properties[name] = new(null, exception.Message, exception);
            }
        }

        return new(properties);
    }

    internal HardwareReading<string> Text(string className, string name, Func<string, string?>? normalize = null) =>
        Read<string>(className, name, raw => raw is string value
            ? normalize is null ? value.Trim() : normalize(value)
            : null, value => !string.IsNullOrEmpty(value));

    internal HardwareReading<int> Number(string className, string name, bool allowZero = false) =>
        Read(className, name, raw => Unsigned(raw) is ulong value && value <= int.MaxValue ? (int)value : -1,
            value => value > 0 || (allowZero && value == 0));

    internal HardwareReading<MemoryCapacity> Capacity(string className, string name) =>
        Read<MemoryCapacity>(className, name, raw => Unsigned(raw) is > 0 and ulong bytes ? new MemoryCapacity(bytes) : null,
            value => value is not null);

    internal char? DriveLetter(string name) => properties.GetValueOrDefault(name).Value switch
    {
        char value => value,
        ushort value => (char)value,
        string { Length: 1 } value => value[0],
        _ => null
    };

    internal HardwareReading<ulong> Counter(string type, string name) =>
        Read(type, name, raw => Unsigned(raw) ?? 0UL, _ => Unsigned(properties.GetValueOrDefault(name).Value!) != null);

    internal HardwareReading<bool> Flag(string type, string name) =>
        Read(type, name, raw => raw is true, _ => properties.GetValueOrDefault(name).Value is bool);

    internal HardwareReading<string> Chemistry(string type) =>
        Read<string>(type, "Chemistry", raw => raw switch
        {
            // BATTERY_WMI_STATIC_DATA.Chemistry is a packed four-character ULONG on Windows.
            uint code => System.Text.Encoding.ASCII.GetString(BitConverter.GetBytes(code)).TrimEnd('\0', ' '),
            byte[] bytes => System.Text.Encoding.ASCII.GetString(bytes).TrimEnd('\0', ' '),
            string text => text.Trim(),
            _ => null
        }, value => !string.IsNullOrEmpty(value));

    private HardwareReading<T> Read<T>(string className, string name, Func<object, T?> interpret,
        Func<T?, bool> isAvailable) where T : notnull
    {
        string source = $"WMI {className}.{name}";
        CimProperty property = properties.GetValueOrDefault(name);
        if ((Error ?? property.Error) is { } exception)
            return ReadingErrors.From<T>(source, exception);
        if (Unmatched)
            return HardwareReading<T>.NotAvailable(source, reason: NotAvailableReason.NoInstance);
        if ((ErrorMessage ?? property.ErrorMessage) is { } error)
        {
            return HardwareReading<T>.Failed(source, error,
                MissingInstance ? ReadingFailureReason.MissingInstance : ReadingFailureReason.TechnicalError);
        }

        string? raw = Convert.ToString(property.Value, CultureInfo.InvariantCulture);
        T? value = property.Value is { } original ? interpret(original) : default;
        return property.Value is not null && isAvailable(value)
            ? HardwareReading<T>.Ok(source, value!, raw)
            : HardwareReading<T>.NotAvailable(source, property.Value is null ? null : raw);
    }

    private static ulong? Unsigned(object raw) => raw switch
    {
        byte value => value,
        ushort value => value,
        uint value => value,
        ulong value => value,
        _ => null
    };
}
