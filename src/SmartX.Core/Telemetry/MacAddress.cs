using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json.Serialization;

namespace SmartX.Core.Telemetry;

// A 48-bit MAC address identifying one mesh node.
//
// Stored as a value type packed into a ulong so it can be used efficiently as a dictionary key
// without allocating a string for every device lookup.
[JsonConverter(typeof(MacAddressJsonConverter))]
public readonly struct MacAddress : IEquatable<MacAddress>, IComparable<MacAddress>, IFormattable
{
    public const int OctetCount = 6;

    private const ulong AddressMask = 0x0000_FFFF_FFFF_FFFFUL;

    private readonly ulong _value;

    private MacAddress(ulong value) => _value = value & AddressMask;

    // The all-zero address, used to mean "not set".
    public static MacAddress Empty => default;

    public bool IsEmpty => _value == 0UL;

    // True when the multicast bit is set. A sensor must report from its own unicast address, so
    // a multicast source means the device is misconfigured.
    public bool IsMulticast => (GetOctet(0) & 0x01) != 0;

    // Returns the octet at index, 0 being the most significant.
    public byte GetOctet(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, OctetCount);

        int shift = (OctetCount - 1 - index) * 8;
        return (byte)((_value >> shift) & 0xFF);
    }

    public static MacAddress FromOctets(ReadOnlySpan<byte> octets)
    {
        if (octets.Length != OctetCount)
        {
            throw new ArgumentException(
                $"A MAC address needs exactly {OctetCount} octets but {octets.Length} were given.",
                nameof(octets));
        }

        ulong value = 0UL;
        foreach (byte octet in octets)
        {
            value = (value << 8) | octet;
        }

        return new MacAddress(value);
    }

    // Parses AA:BB:CC:DD:EE:FF, AA-BB-CC-DD-EE-FF, AABB.CCDD.EEFF or the bare hex form.
    //
    // Separators must be used consistently. Mixed separators are rejected rather than guessed
    // at, because quietly accepting a malformed address creates duplicate device records.
    public static bool TryParse(ReadOnlySpan<char> text, out MacAddress address)
    {
        address = default;
        text = text.Trim();

        if (text.IsEmpty)
        {
            return false;
        }

        Span<byte> octets = stackalloc byte[OctetCount];
        int octetIndex = 0;
        int nibbleCount = 0;
        byte current = 0;
        char separator = '\0';

        foreach (char c in text)
        {
            if (c is ':' or '-' or '.')
            {
                if (nibbleCount % 2 != 0)
                {
                    return false;
                }

                if (separator == '\0')
                {
                    separator = c;
                }
                else if (separator != c)
                {
                    return false;
                }

                continue;
            }

            int digit = HexValue(c);
            if (digit < 0)
            {
                return false;
            }

            current = (byte)(((uint)current << 4) | (uint)digit);
            nibbleCount++;

            if (nibbleCount % 2 == 0)
            {
                if (octetIndex >= OctetCount)
                {
                    return false;
                }

                octets[octetIndex++] = current;
                current = 0;
            }
        }

        if (octetIndex != OctetCount || nibbleCount != OctetCount * 2)
        {
            return false;
        }

        address = FromOctets(octets);
        return true;
    }

    public static bool TryParse([NotNullWhen(true)] string? text, out MacAddress address)
    {
        if (text is null)
        {
            address = default;
            return false;
        }

        return TryParse(text.AsSpan(), out address);
    }

    public static MacAddress Parse(string text) =>
        TryParse(text, out MacAddress address)
            ? address
            : throw new FormatException($"'{text}' is not a valid MAC address.");

    private static int HexValue(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'f' => c - 'a' + 10,
        >= 'A' and <= 'F' => c - 'A' + 10,
        _ => -1,
    };

    public static bool operator ==(MacAddress left, MacAddress right) => left._value == right._value;

    public static bool operator !=(MacAddress left, MacAddress right) => left._value != right._value;

    public static bool operator <(MacAddress left, MacAddress right) => left._value < right._value;

    public static bool operator >(MacAddress left, MacAddress right) => left._value > right._value;

    public static bool operator <=(MacAddress left, MacAddress right) => left._value <= right._value;

    public static bool operator >=(MacAddress left, MacAddress right) => left._value >= right._value;

    public bool Equals(MacAddress other) => _value == other._value;

    public override bool Equals(object? obj) => obj is MacAddress other && Equals(other);

    public override int GetHashCode() => _value.GetHashCode();

    public int CompareTo(MacAddress other) => _value.CompareTo(other._value);

    public override string ToString() => ToString("C", CultureInfo.InvariantCulture);

    // Formats the address: "C" colon-separated, "D" hyphen-separated, "N" bare hex.
    public string ToString(string? format, IFormatProvider? formatProvider)
    {
        char separator = (format ?? "C").ToUpperInvariant() switch
        {
            "C" or "" => ':',
            "D" => '-',
            "N" => '\0',
            _ => throw new FormatException($"Unsupported MAC address format '{format}'."),
        };

        int length = separator == '\0' ? OctetCount * 2 : (OctetCount * 3) - 1;

        return string.Create(length, (_value, separator), static (span, state) =>
        {
            (ulong value, char sep) = state;
            int cursor = 0;

            for (int i = 0; i < OctetCount; i++)
            {
                if (i > 0 && sep != '\0')
                {
                    span[cursor++] = sep;
                }

                int shift = (OctetCount - 1 - i) * 8;
                byte octet = (byte)((value >> shift) & 0xFF);
                span[cursor++] = HexDigit(octet >> 4);
                span[cursor++] = HexDigit(octet & 0x0F);
            }
        });
    }

    private static char HexDigit(int value) => (char)(value < 10 ? '0' + value : 'A' + (value - 10));
}
