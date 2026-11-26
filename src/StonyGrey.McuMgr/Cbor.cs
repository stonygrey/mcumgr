// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

using System.Formats.Cbor;

namespace StonyGrey.McuMgr;

/// <summary>
/// Builds the CBOR map that is the body of a request. A field whose value is
/// null is left out, which is how an optional field is omitted.
/// </summary>
public sealed class CborMapBuilder
{
    private readonly List<(string Key, object Value)> _fields = [];

    public CborMapBuilder Add(string key, object? value)
    {
        if (value is not null)
        {
            _fields.Add((key, value));
        }

        return this;
    }

    public byte[] Encode()
    {
        var writer = new CborWriter();
        writer.WriteStartMap(_fields.Count);
        foreach (var (key, value) in _fields)
        {
            writer.WriteTextString(key);
            Write(writer, value);
        }

        writer.WriteEndMap();
        return writer.Encode();
    }

    private static void Write(CborWriter writer, object value)
    {
        switch (value)
        {
            case string text:
                writer.WriteTextString(text);
                break;
            case bool flag:
                writer.WriteBoolean(flag);
                break;
            case int number:
                writer.WriteInt64(number);
                break;
            case long number:
                writer.WriteInt64(number);
                break;
            case uint number:
                writer.WriteUInt64(number);
                break;
            case byte[] bytes:
                writer.WriteByteString(bytes);
                break;
            case ReadOnlyMemory<byte> bytes:
                writer.WriteByteString(bytes.Span);
                break;
            case IEnumerable<string> texts:
                writer.WriteStartArray(null);
                foreach (var text in texts)
                {
                    writer.WriteTextString(text);
                }

                writer.WriteEndArray();
                break;
            case IEnumerable<int> numbers:
                writer.WriteStartArray(null);
                foreach (var number in numbers)
                {
                    writer.WriteInt64(number);
                }

                writer.WriteEndArray();
                break;
            default:
                throw new ArgumentException($"A value of type {value.GetType().Name} cannot be written to a request.");
        }
    }
}

/// <summary>
/// Reads a reply's CBOR into plain .NET values: a map becomes a dictionary
/// keyed by text, an array a list, an integer a <see cref="long"/>, a byte
/// string a byte array, and a text string a <see cref="string"/>.
/// </summary>
public static class CborValue
{
    public static object? Read(CborReader reader)
    {
        switch (reader.PeekState())
        {
            case CborReaderState.StartMap:
                var map = new Dictionary<string, object?>();
                reader.ReadStartMap();
                while (reader.PeekState() != CborReaderState.EndMap)
                {
                    // MCUmgr keys are text. A key of another type is read and
                    // stored under its text form.
                    var key = Read(reader)?.ToString() ?? string.Empty;
                    map[key] = Read(reader);
                }

                reader.ReadEndMap();
                return map;
            case CborReaderState.StartArray:
                var list = new List<object?>();
                reader.ReadStartArray();
                while (reader.PeekState() != CborReaderState.EndArray)
                {
                    list.Add(Read(reader));
                }

                reader.ReadEndArray();
                return list;
            case CborReaderState.UnsignedInteger:
                return checked((long)reader.ReadUInt64());
            case CborReaderState.NegativeInteger:
                return reader.ReadInt64();
            case CborReaderState.ByteString:
            case CborReaderState.StartIndefiniteLengthByteString:
                return reader.ReadByteString();
            case CborReaderState.TextString:
            case CborReaderState.StartIndefiniteLengthTextString:
                return reader.ReadTextString();
            case CborReaderState.Boolean:
                return reader.ReadBoolean();
            case CborReaderState.Null:
                reader.ReadNull();
                return null;
            case CborReaderState.HalfPrecisionFloat:
            case CborReaderState.SinglePrecisionFloat:
            case CborReaderState.DoublePrecisionFloat:
                return reader.ReadDouble();
            default:
                reader.SkipValue();
                return null;
        }
    }
}

/// <summary>The fields of a reply, with typed access. A field that is absent reads as its default.</summary>
public sealed class McuMgrReply
{
    private readonly IReadOnlyDictionary<string, object?> _fields;

    internal McuMgrReply(IReadOnlyDictionary<string, object?> fields)
    {
        _fields = fields;
    }

    public IReadOnlyDictionary<string, object?> Fields => _fields;

    public bool Has(string key) => _fields.ContainsKey(key);

    public string Text(string key) => _fields.GetValueOrDefault(key) as string ?? string.Empty;

    public string? TextOrNull(string key) => _fields.GetValueOrDefault(key) as string;

    public long Number(string key, long otherwise = 0) => _fields.GetValueOrDefault(key) is long value ? value : otherwise;

    public bool Flag(string key) => _fields.GetValueOrDefault(key) is true;

    public byte[] Bytes(string key) => _fields.GetValueOrDefault(key) as byte[] ?? [];

    public IReadOnlyList<object?> List(string key) => _fields.GetValueOrDefault(key) as List<object?> ?? [];

    public IReadOnlyDictionary<string, object?> Map(string key)
        => _fields.GetValueOrDefault(key) as Dictionary<string, object?> ?? new Dictionary<string, object?>();

    internal static McuMgrReply Of(object? value)
        => new(value as Dictionary<string, object?> ?? new Dictionary<string, object?>());
}
