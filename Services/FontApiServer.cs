using System.IO;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Windows.Threading;
using FontMaker.Services;
using FontMaker.ViewModels;

namespace FontMaker.Services;

/// <summary>
/// Local HTTP API (http://localhost:5058/api) for scripts and AI tools. Every call runs on the UI thread,
/// so it shares the same state and logic as the window.
/// </summary>
public sealed class FontApiServer : IDisposable
{
    public const string Prefix = "http://localhost:5058/";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly MainViewModel _viewModel;
    private readonly Dispatcher _dispatcher;
    private readonly HttpListener _listener = new();

    public FontApiServer(MainViewModel viewModel, Dispatcher dispatcher)
    {
        _viewModel = viewModel;
        _dispatcher = dispatcher;
        _listener.Prefixes.Add(Prefix);
    }

    public void Start()
    {
        _listener.Start();
        _ = ListenAsync();
    }

    public void Dispose()
    {
        if (_listener.IsListening)
        {
            _listener.Stop();
        }

        _listener.Close();
    }

    private async Task ListenAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception) when (!_listener.IsListening)
            {
                return;
            }

            _ = HandleAsync(context);
        }
    }

    private async Task HandleAsync(HttpListenerContext context)
    {
        int status;
        object body;
        try
        {
            (status, body) = await RouteAsync(context.Request);
        }
        catch (Exception ex)
        {
            status = 400;
            body = new { error = ex.Message };
        }

        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(body, JsonOptions);
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.ContentLength64 = bytes.Length;
        await context.Response.OutputStream.WriteAsync(bytes);
        context.Response.Close();
    }

    private async Task<(int Status, object Body)> RouteAsync(HttpListenerRequest request)
    {
        string route = request.HttpMethod + " " + (request.Url?.AbsolutePath ?? "/").TrimEnd('/').ToLowerInvariant();
        switch (route)
        {
            case "GET /api/status":
                return (200, await OnUi(Status));

            case "GET /api/hebrew-order":
                return (200, new { characters = HebrewAlphabet.Order, count = HebrewAlphabet.Order.Length });

            case "POST /api/import-sheet":
                return (200, await ImportSheetAsync(await ReadBodyAsync<ImportSheetRequest>(request)));

            case "POST /api/export":
                return (200, await ExportAsync(await ReadBodyAsync<ExportRequest>(request)));

            default:
                return (404, new { error = "נתיב לא קיים. הנתיבים: GET /api/status, GET /api/hebrew-order, POST /api/import-sheet, POST /api/export" });
        }
    }

    private object Status() => new
    {
        fontName = _viewModel.FontName,
        cellWidth = _viewModel.CellWidth,
        cellHeight = _viewModel.CellHeight,
        glyphCount = _viewModel.Glyphs.Count,
        glyphsWithInk = _viewModel.Glyphs.Count(g => g.HasInk),
        characters = new string(_viewModel.Glyphs.Select(g => g.Character).Order().ToArray()),
    };

    private Task<object> ImportSheetAsync(ImportSheetRequest request) => OnUi<object>(() =>
    {
        // Spaces are ignored, so "א ב ג" and "אבג" mean the same thing. Default is the full Hebrew alef-bet.
        var characters = (request.Characters ?? HebrewAlphabet.Order)
            .Where(c => !char.IsWhiteSpace(c))
            .Select(c => c.ToString())
            .ToList();
        string status = request.Boxes is { Length: > 0 }
            ? _viewModel.ImportSheetWithBoxes(request.Path, characters, request.Boxes.Select(b => new DetectedLetter(b[0], b[1], b[2], b[3], b[4], b[1] + b[3])).ToList())
            : _viewModel.ImportSheetWithCharacters(request.Path, characters, request.RightToLeft ?? true);
        return new { status, glyphCount = _viewModel.Glyphs.Count };
    });

    private Task<object> ExportAsync(ExportRequest request) => OnUi<object>(() =>
    {
        string message = _viewModel.ExportTo(Path.ChangeExtension(request.Path, ".fnt"));
        return new { message };
    });

    private Task<T> OnUi<T>(Func<T> action) => _dispatcher.InvokeAsync(action).Task;

    private static async Task<T> ReadBodyAsync<T>(HttpListenerRequest request)
    {
        using var reader = new StreamReader(request.InputStream, Encoding.UTF8);
        string json = await reader.ReadToEndAsync();
        return JsonSerializer.Deserialize<T>(json, JsonOptions) ?? throw new InvalidOperationException("גוף הבקשה ריק.");
    }

    /// <summary>Each box is [x, y, width, height, line] in sheet pixels. When given, these replace automatic detection.</summary>
    private sealed record ImportSheetRequest(string Path, string? Characters, bool? RightToLeft, int[][]? Boxes);

    private sealed record ExportRequest(string Path);
}
