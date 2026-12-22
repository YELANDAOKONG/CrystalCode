using System.Buffers;
using System.Text.Json;
using System.Text.RegularExpressions;

using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace CrystalCode.Engine.Home;

internal static partial class HomeCatalogFile
{
    private const int MaxDepth = 64;
    private static readonly string[] Extensions = [".json", ".yaml", ".yml"];

    public static IEnumerable<string> Enumerate(string directory) =>
        Extensions.SelectMany(extension => Directory.EnumerateFiles(directory, "*" + extension));

    public static string? Find(string directory, string name) =>
        Extensions.Select(extension => Path.Combine(directory, name + extension)).FirstOrDefault(File.Exists);

    public static JsonDocument Read(string path)
    {
        if (Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase))
        {
            return JsonDocument.Parse(AtomicFile.ReadText(path), HomeJson.ProviderCatalogReadOptions);
        }

        using var reader = File.OpenText(path);
        var parser = new Parser(reader);
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { MaxDepth = MaxDepth });
        try
        {
            parser.Consume<StreamStart>();
            parser.Consume<DocumentStart>();
            WriteNode(parser, writer, 0);
            parser.Consume<DocumentEnd>();
            if (!parser.TryConsume<StreamEnd>(out _))
            {
                throw Invalid("Only one YAML document is supported.", parser.Current!.Start);
            }
        }
        catch (YamlException exception)
        {
            // Parser exception text may include contents from a provider file.
            throw Invalid("Invalid YAML syntax.", exception.Start);
        }

        writer.Flush();
        return JsonDocument.Parse(buffer.WrittenMemory);
    }

    private static void WriteNode(IParser parser, Utf8JsonWriter writer, int depth)
    {
        var node = ReadNode(parser);
        if (depth == MaxDepth && node is MappingStart or SequenceStart)
        {
            throw Invalid($"YAML nesting cannot exceed {MaxDepth} levels.", node.Start);
        }

        switch (node)
        {
            case MappingStart:
                writer.WriteStartObject();
                var keys = new HashSet<string>(StringComparer.Ordinal);
                while (!parser.TryConsume<MappingEnd>(out _))
                {
                    var keyNode = ReadNode(parser);
                    if (keyNode is not Scalar key)
                    {
                        throw Invalid("YAML mapping keys must be scalars.", keyNode.Start);
                    }

                    if (!keys.Add(key.Value))
                    {
                        throw Invalid("Duplicate YAML mapping key.", key.Start);
                    }

                    writer.WritePropertyName(key.Value);
                    WriteNode(parser, writer, depth + 1);
                }

                writer.WriteEndObject();
                break;
            case SequenceStart:
                writer.WriteStartArray();
                while (!parser.TryConsume<SequenceEnd>(out _))
                {
                    WriteNode(parser, writer, depth + 1);
                }

                writer.WriteEndArray();
                break;
            case Scalar scalar:
                WriteScalar(writer, scalar);
                break;
            default:
                throw Invalid("Unsupported YAML node.", node.Start);
        }
    }

    private static NodeEvent ReadNode(IParser parser)
    {
        if (parser.TryConsume<AnchorAlias>(out var alias))
        {
            throw Invalid("YAML aliases are not supported.", alias.Start);
        }

        var node = parser.Consume<NodeEvent>();
        if (!node.Anchor.IsEmpty || !node.Tag.IsEmpty)
        {
            throw Invalid("YAML anchors and explicit tags are not supported.", node.Start);
        }

        return node;
    }

    private static void WriteScalar(Utf8JsonWriter writer, Scalar scalar)
    {
        var value = scalar.Value;
        if (scalar.Style != ScalarStyle.Plain)
        {
            writer.WriteStringValue(value);
        }
        else if (value is "" or "~" or "null" or "Null" or "NULL")
        {
            writer.WriteNullValue();
        }
        else if (value is "true" or "True" or "TRUE" or "false" or "False" or "FALSE")
        {
            writer.WriteBooleanValue(value.Equals("true", StringComparison.OrdinalIgnoreCase));
        }
        else if (JsonNumber().IsMatch(value))
        {
            writer.WriteRawValue(value);
        }
        else
        {
            writer.WriteStringValue(value);
        }
    }

    private static JsonException Invalid(string message, Mark mark) =>
        new($"{message} Line {mark.Line}, column {mark.Column}.");

    [GeneratedRegex(@"\A-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?\z", RegexOptions.NonBacktracking)]
    private static partial Regex JsonNumber();
}
