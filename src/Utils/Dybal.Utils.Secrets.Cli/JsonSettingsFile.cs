using System.Globalization;
using System.Text;
using System.Text.Json;
using Dybal.Utils.Extensions.Configuration.Secrets;

namespace Dybal.Utils.Secrets.Cli;

internal sealed record Setting(string Path, JsonTokenType Kind, string? Value, int Offset, int Length)
{
    public bool IsEncrypted => Value is not null && ConfigurationSecrets.IsEncrypted(Value);
}

internal sealed class JsonSettingsFile
{
    private readonly string fileName;
    private readonly byte[] content;
    private readonly Dictionary<string, Setting> settings = new(StringComparer.OrdinalIgnoreCase);

    public JsonSettingsFile(string file)
    {
        fileName = Path.GetFullPath(file);
        content = File.ReadAllBytes(fileName);
        var preamble = Encoding.UTF8.Preamble;
        var start = content.AsSpan().StartsWith(preamble) ? preamble.Length : 0;
        var reader = new Utf8JsonReader(content.AsSpan(start), new JsonReaderOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip
        });
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            throw new CommandException("The settings file must contain one JSON object.");

        ReadObject(ref reader, "", start);
        if (reader.Read())
            throw new JsonException();
    }

    public IEnumerable<Setting> Encrypted => settings.Values.Where(x => x.IsEncrypted);

    public Setting Find(string path) => settings.TryGetValue(path, out var item)
        ? item
        : throw new CommandException("The path must identify an existing JSON leaf.");

    public IEnumerable<string> Differences(JsonSettingsFile other)
    {
        foreach (var before in Encrypted)
        {
            if (!other.settings.TryGetValue(before.Path, out var after))
                yield return $"Removed {before.Path}";
            else if (!after.IsEncrypted)
                yield return $"No longer encrypted {before.Path}";
            else if (before.Value != after.Value)
                yield return $"Changed {before.Path}";
        }

        foreach (var after in other.Encrypted)
        {
            if (!settings.TryGetValue(after.Path, out var before) || !before.IsEncrypted)
                yield return $"Added {after.Path}";
        }
    }

    public void Replace(IReadOnlyDictionary<Setting, string> changes, CancellationToken cancellationToken)
    {
        EnsureUnchanged();
        var directory = Path.GetDirectoryName(fileName)!;
        var tempFile = Path.Combine(directory, Path.GetRandomFileName());
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        var stream = new FileStream(tempFile, options);
        try
        {
            using (stream)
            {
                var current = 0;
                foreach (var (item, encrypted) in changes.OrderBy(pair => pair.Key.Offset))
                {
                    if (!ConfigurationSecrets.IsEncrypted(encrypted))
                        throw new CommandException("Only encrypted values can be written.");
                    stream.Write(content.AsSpan(current, item.Offset - current));
                    stream.Write(JsonSerializer.SerializeToUtf8Bytes(encrypted));
                    current = item.Offset + item.Length;
                }
                stream.Write(content.AsSpan(current));
                stream.Flush(flushToDisk: true);
            }

            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(tempFile, File.GetUnixFileMode(fileName));
            cancellationToken.ThrowIfCancellationRequested();
            EnsureUnchanged();
            File.Replace(tempFile, fileName, null);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    private void EnsureUnchanged()
    {
        if (File.GetAttributes(fileName).HasFlag(FileAttributes.ReparsePoint) ||
            !content.AsSpan().SequenceEqual(File.ReadAllBytes(fileName)))
            throw new CommandException("The file is a link or has changed since it was read. No changes were written.");
    }

    private void ReadObject(ref Utf8JsonReader reader, string parent, int start)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var name = reader.GetString()!;
            if (name.Length == 0 || name != name.Trim() || name.Contains(':') ||
                name.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator))
                throw new CommandException("The JSON contains an invalid .NET configuration path segment.");
            if (!names.Add(name))
                throw new CommandException("Duplicate property names are not allowed, including case-only variations.");
            if (!reader.Read())
                throw new JsonException();

            ReadValue(ref reader, parent.Length == 0 ? name : $"{parent}:{name}", start);
        }
        if (reader.TokenType != JsonTokenType.EndObject)
            throw new JsonException();
    }

    private void ReadValue(ref Utf8JsonReader reader, string path, int start)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.StartObject:
                ReadObject(ref reader, path, start);
                break;
            case JsonTokenType.StartArray:
                var index = 0;
                while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                {
                    var child = index++.ToString(CultureInfo.InvariantCulture);
                    ReadValue(ref reader, $"{path}:{child}", start);
                }
                if (reader.TokenType != JsonTokenType.EndArray)
                    throw new JsonException();
                break;
            default:
                var value = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
                settings.Add(path, new Setting(path, reader.TokenType, value,
                    start + (int)reader.TokenStartIndex, (int)(reader.BytesConsumed - reader.TokenStartIndex)));
                break;
        }
    }
}
