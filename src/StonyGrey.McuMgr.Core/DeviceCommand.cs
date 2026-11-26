// Copyright © 2026 Stony Grey LLC.
// SPDX-License-Identifier: MIT

namespace StonyGrey.McuMgr.Core;

public enum ParameterKind
{
    /// <summary>Text, passed as it is typed.</summary>
    Text,

    /// <summary>Bytes, typed in hexadecimal.</summary>
    Hex,

    /// <summary>The words of a shell command: the rest of the command line, or one line split at spaces.</summary>
    Words,

    /// <summary>The content of a file the user chooses.</summary>
    InputFile,
}

/// <summary>One value a command takes. The user interface asks for it by <see cref="Name"/>.</summary>
public sealed record Parameter(string Name, string Description, ParameterKind Kind = ParameterKind.Text, bool Optional = false);

/// <summary>The values of a command's parameters, by parameter name. An optional parameter the user left out is absent.</summary>
public sealed class Arguments(IReadOnlyDictionary<string, object> values)
{
    public string Text(string name) => (string)values[name];

    public string? TextOrNull(string name) => values.GetValueOrDefault(name) as string;

    public byte[] Bytes(string name) => (byte[])values[name];

    public byte[]? BytesOrNull(string name) => values.GetValueOrDefault(name) as byte[];

    public string[] Words(string name) => (string[])values[name];

    /// <summary>Converts what the user typed for a parameter to the type the command reads.</summary>
    public static object Convert(Parameter parameter, string typed) => parameter.Kind switch
    {
        ParameterKind.Hex => System.Convert.FromHexString(typed.Replace(" ", string.Empty)),
        ParameterKind.Words => typed.Split(' ', StringSplitOptions.RemoveEmptyEntries),
        _ => typed,
    };
}

/// <summary>
/// What a command returned: a line of text, a table, a file to save, or a
/// combination. The user interface decides how each is shown.
/// </summary>
public sealed record Report(string? Text = null, IReadOnlyList<string>? Columns = null, IReadOnlyList<IReadOnlyList<string>>? Rows = null, byte[]? File = null, string? FileName = null)
{
    public static Report Table(IReadOnlyList<string> columns, IEnumerable<IReadOnlyList<string>> rows) => new(Columns: columns, Rows: [.. rows]);
}

/// <summary>
/// One command a user can run against a device. <see cref="Group"/> is the
/// MCUmgr group it belongs to, which both user interfaces use as a heading.
/// </summary>
public sealed record DeviceCommand(
    string Group,
    string Name,
    string Description,
    IReadOnlyList<Parameter> Parameters,
    Func<McuMgrClient, Arguments, CancellationToken, Task<Report>> Run);
