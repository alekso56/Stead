using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using Rmb.Images;

namespace Rmb.Bridge.Images;

/// <summary>
/// The files server's get_image and send_image as the AI app sees them: the PC handles bytes, the Bridge handles
/// the file on the AI user's PC (M3n-C1 §6.2).
/// </summary>
internal static class ImageCopyTools
{
    private const string FilesServer = "files";
    private const string GetImage = "get_image";
    private const string SendImage = "send_image";

    private static readonly JsonElement GetInputs = Schema("""
        {"type":"object","properties":{
        "path":{"type":"string","description":"Absolute path of the image in a shared folder on this PC."},
        "name":{"type":"string","description":"File name for the copy on your user's PC. The image's own name when left out."},
        "replace":{"type":"boolean","description":"Replace a copy that already has this name.","default":false}},
        "required":["path"]}
        """);

    private static readonly JsonElement SendInputs = Schema("""
        {"type":"object","properties":{
        "file":{"type":"string","description":"The image on your user's PC: a name or full path in the transfer folder."},
        "path":{"type":"string","description":"Absolute path to save it at, in a shared folder on this PC."},
        "replace":{"type":"boolean","description":"Replace a file that is already there.","default":false}},
        "required":["file","path"]}
        """);

    public static bool Handles(string serverName, string toolName) =>
        serverName == FilesServer && toolName is GetImage or SendImage;

    /// <summary>The PC's tool with the AI PC's inputs and description.</summary>
    public static Tool Adapt(Tool tool, ImageTransfer transfer)
    {
        var get = tool.Name == GetImage;
        return new Tool
        {
            Name = tool.Name,
            Title = tool.Title,
            Description = get
                ? ImageToolTexts.GetImage
                : $"{ImageToolTexts.SendImage} The transfer folder on your user's PC is {transfer.Folder}",
            InputSchema = get ? GetInputs : SendInputs,
            // get_image writes on the AI user's PC, whatever the PC says about its own side.
            Annotations = get ? new ToolAnnotations { Title = tool.Annotations?.Title, ReadOnlyHint = false } : tool.Annotations,
            Icons = tool.Icons,
            Meta = tool.Meta,
        };
    }

    /// <param name="forward">Sends <paramref name="parameters"/>, as they are when it is called, to the PC.</param>
    public static async Task<CallToolResult> CallAsync(ImageTransfer transfer, string targetAlias, CallToolRequestParams parameters,
        Func<Task<CallToolResult>> forward, CancellationToken cancellationToken)
    {
        try
        {
            return parameters.Name == GetImage
                ? await GetAsync(transfer, targetAlias, parameters, forward, cancellationToken).ConfigureAwait(false)
                : await SendAsync(transfer, parameters, forward, cancellationToken).ConfigureAwait(false);
        }
        catch (ImageTransferException exception)
        {
            return new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = exception.Message }] };
        }
    }

    private static async Task<CallToolResult> GetAsync(ImageTransfer transfer, string targetAlias, CallToolRequestParams parameters,
        Func<Task<CallToolResult>> forward, CancellationToken cancellationToken)
    {
        var path = RequiredText(parameters, "path");
        var name = OptionalText(parameters, "name");
        var replace = OptionalFlag(parameters, "replace");
        parameters.Arguments = Arguments(("path", path));
        var result = await forward().ConfigureAwait(false);
        if (result.IsError == true)
        {
            return result;
        }

        var image = result.Content.OfType<ImageContentBlock>().FirstOrDefault();
        string text;
        try
        {
            if (image is null)
            {
                throw new ImageTransferException("The PC did not return an image.");
            }

            var bytes = Decode(image);
            var saved = await transfer.SaveAsync(targetAlias, path, bytes, name, replace, cancellationToken).ConfigureAwait(false);
            var kind = ImageFile.Detect(bytes.Span)!.Value;
            text = $"Saved {saved} ({ImageFile.Describe(kind, bytes.Length)}). The image is on your user's PC.";
        }
        catch (ImageTransferException exception)
        {
            // The rest of the answer, such as the owner's chat message, still reaches the AI.
            text = exception.Message;
            result.IsError = true;
        }

        result.Content = [new TextContentBlock { Text = text }, .. result.Content.Where(block => block != image)];
        result.StructuredContent = null;
        return result;
    }

    private static async Task<CallToolResult> SendAsync(ImageTransfer transfer, CallToolRequestParams parameters,
        Func<Task<CallToolResult>> forward, CancellationToken cancellationToken)
    {
        var file = RequiredText(parameters, "file");
        var path = RequiredText(parameters, "path");
        var replace = OptionalFlag(parameters, "replace");
        var image = await transfer.ReadAsync(file, cancellationToken).ConfigureAwait(false);
        parameters.Arguments = Arguments(("path", path), ("data", Convert.ToBase64String(image.Bytes)), ("replace", replace));
        return await forward().ConfigureAwait(false);
    }

    private static ReadOnlyMemory<byte> Decode(ImageContentBlock image)
    {
        try
        {
            return image.DecodedData;
        }
        catch (FormatException)
        {
            throw new ImageTransferException("The PC returned a damaged image.");
        }
    }

    private static string RequiredText(CallToolRequestParams parameters, string input) =>
        OptionalText(parameters, input) is { Length: > 0 } text
            ? text
            : throw new ImageTransferException($"{parameters.Name} needs '{input}' as text.");

    private static string? OptionalText(CallToolRequestParams parameters, string input) => Input(parameters, input) switch
    {
        null => null,
        { ValueKind: JsonValueKind.String } value => value.GetString(),
        _ => throw new ImageTransferException($"'{input}' must be text."),
    };

    private static bool OptionalFlag(CallToolRequestParams parameters, string input) => Input(parameters, input) switch
    {
        null => false,
        { ValueKind: JsonValueKind.True } => true,
        { ValueKind: JsonValueKind.False } => false,
        _ => throw new ImageTransferException($"'{input}' must be true or false."),
    };

    private static JsonElement? Input(CallToolRequestParams parameters, string input) =>
        parameters.Arguments is { } arguments && arguments.TryGetValue(input, out var value) && value.ValueKind != JsonValueKind.Null
            ? value
            : null;

    private static Dictionary<string, JsonElement> Arguments(params (string Name, object Value)[] inputs) =>
        inputs.ToDictionary(input => input.Name, input => JsonSerializer.SerializeToElement(input.Value, McpJsonUtilities.DefaultOptions));

    private static JsonElement Schema(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
