using System.Text;
using System.Text.Json.Nodes;

namespace Resonite.Code.LanguageServer;

// The base protocol of LSP: each message is a Content-Length header block, a blank line and that many bytes
// of UTF-8 JSON.
public sealed class MessageStream(Stream input, Stream output)
{
    private const string LengthHeader = "Content-Length:";
    private readonly object writeLock = new();

    // Null at the end of the input.
    public JsonObject? Read()
    {
        int? length = null;
        while (true)
        {
            var line = ReadHeaderLine();
            if (line is null)
                return null;
            if (line.Length == 0)
                break;
            if (line.StartsWith(LengthHeader, StringComparison.OrdinalIgnoreCase))
                length = int.Parse(line[LengthHeader.Length..].Trim(), System.Globalization.CultureInfo.InvariantCulture);
        }

        if (length is null)
            throw new InvalidDataException("a message without Content-Length");
        var body = new byte[length.Value];
        var read = 0;
        while (read < body.Length)
        {
            var count = input.Read(body, read, body.Length - read);
            if (count == 0)
                return null;
            read += count;
        }

        return JsonNode.Parse(body) as JsonObject ?? throw new InvalidDataException("a message that is not a JSON object");
    }

    public void Write(JsonObject message)
    {
        var body = Encoding.UTF8.GetBytes(message.ToJsonString());
        var header = Encoding.ASCII.GetBytes($"{LengthHeader} {body.Length}\r\n\r\n");
        lock (writeLock)
        {
            output.Write(header);
            output.Write(body);
            output.Flush();
        }
    }

    private string? ReadHeaderLine()
    {
        var line = new StringBuilder();
        while (true)
        {
            var next = input.ReadByte();
            if (next < 0)
                return line.Length == 0 ? null : line.ToString();
            if (next == '\n')
                return line.ToString().TrimEnd('\r');
            line.Append((char)next);
        }
    }
}
