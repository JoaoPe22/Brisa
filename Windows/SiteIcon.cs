using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;

namespace Brisa;

/// Ícone nítido do site: o motor só entrega um de 16 pixels, que fica borrado na barra lateral.
/// Quem abre a imagem é o motor, isolado do computador, e ao Brisa chegam só os pixels prontos: uma imagem
/// maliciosa não tem o que explorar aqui.
static partial class SiteIcon
{
    const int Largest = 64, Smallest = 32, MaxBytes = 512_000;

    /// Experimenta os ícones que a página oferece, do melhor para o pior. Roda em um mundo à parte: a página
    /// não vê nem muda este código. `given` é uma imagem já baixada, que outro site não deixou ler.
    const string Finder = """
        (async (favicon, given) => {
          const largest = 64, smallest = 32;
          const draw = (url, isVector) => new Promise(done => {
            const image = new Image();
            image.crossOrigin = 'anonymous';
            image.onerror = () => done('blocked');
            image.onload = () => {
              try {
                const width = image.naturalWidth || largest, height = image.naturalHeight || largest, long = Math.max(width, height);
                const side = isVector ? largest : Math.min(largest, long);
                if (side < smallest) return done(null);
                const pen = new OffscreenCanvas(side, side).getContext('2d'), scale = side / long;
                pen.imageSmoothingQuality = 'high';
                pen.drawImage(image, (side - width * scale) / 2, (side - height * scale) / 2, width * scale, height * scale);
                const pixels = pen.getImageData(0, 0, side, side).data;
                if (!pixels.some((value, index) => index % 4 === 3 && value > 0)) return done(null);
                let text = '';
                for (const value of pixels) text += String.fromCharCode(value);
                done({ pixels: btoa(text) });
              } catch { done(null); }
            };
            setTimeout(() => done(null), 4000);
            image.src = url;
          });
          if (given) {
            const result = await draw(given, given.startsWith('data:image/svg'));
            return result?.pixels ? result : {};
          }
          const found = [...document.querySelectorAll('link[rel][href]')]
            .filter(link => !link.media || matchMedia(link.media).matches)
            .map(link => {
              const size = parseInt(link.sizes?.value) || 0;
              const isVector = /svg/i.test(link.type) || /\.svg($|\?)/i.test(link.href);
              const rank = /apple-touch-icon/i.test(link.rel) ? 5 : !link.relList.contains('icon') ? 9
                : isVector ? 0 : size >= largest ? 1 + size / 1e5 : size === 0 ? 2 : size >= smallest ? 3 : 6;
              return { url: link.href, isVector, rank };
            })
            .filter(icon => icon.rank < 9);
          if (favicon) found.push({ url: favicon, isVector: /\.svg($|\?)/i.test(favicon), rank: 4 });
          found.sort((a, b) => a.rank - b.rank);
          const seen = new Set();
          let blocked;
          for (const icon of found) {
            if (seen.has(icon.url) || seen.size === 5 || !/^(https?|data|blob):/i.test(icon.url)) continue;
            seen.add(icon.url);
            const result = await draw(icon.url, icon.isVector);
            if (result?.pixels) return result;
            if (result === 'blocked' && /^https?:/i.test(icon.url)) blocked ??= icon.url;
          }
          return { blocked };
        })
        """;

    /// PNG do melhor ícone, ou null se a página não tem um maior que o do motor.
    public static Task<byte[]?> Read(CoreWebView2 core) => Read(core, core.FaviconUri, null);

    /// PNG de uma imagem que a página escolheu, como a de uma notificação; null se ela não abre.
    public static Task<byte[]?> Read(CoreWebView2 core, string url) => Read(core, "", url);

    static async Task<byte[]?> Read(CoreWebView2 core, string favicon, string? chosen)
    {
        try
        {
            using var tree = await Call(core, "Page.getFrameTree", new { });
            var frame = tree.RootElement.GetProperty("frameTree").GetProperty("frame").GetProperty("id").GetString()!;
            using var world = await Call(core, "Page.createIsolatedWorld", new { frameId = frame, worldName = "brisa" });
            var context = world.RootElement.GetProperty("executionContextId").GetInt32();

            var (pixels, blocked) = await Find(core, context, favicon, chosen);
            if (chosen?.StartsWith("http", StringComparison.OrdinalIgnoreCase) == true) blocked = chosen;
            // A imagem de outro site só passa pelo mundo à parte: a página não pode usar o Brisa para lê-la.
            if (pixels is null && blocked != null && await Download(core, frame, blocked) is { } image)
                (pixels, _) = await Find(core, context, "", image);
            return pixels is null ? null : Png(pixels);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or FormatException or ArgumentException)
        {
            return null; // A página mudou no meio, ou o motor respondeu outra coisa.
        }
    }

    static async Task<(byte[]? Pixels, string? Blocked)> Find(CoreWebView2 core, int context, string favicon, string? given)
    {
        using var answer = await Call(core, "Runtime.evaluate", new
        {
            expression = $"{Finder}({JsonSerializer.Serialize(favicon)},{JsonSerializer.Serialize(given)})",
            contextId = context,
            awaitPromise = true,
            returnByValue = true,
        });
        if (!answer.RootElement.GetProperty("result").TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Object) return default;
        return (value.TryGetProperty("pixels", out var pixels) ? pixels.GetBytesFromBase64() : null,
                value.TryGetProperty("blocked", out var blocked) ? blocked.GetString() : null);
    }

    /// Baixa pela rede da própria página (mesmo perfil e mesmo anonimato), sem mandar cookies.
    static async Task<string?> Download(CoreWebView2 core, string frame, string url)
    {
        using var answer = await Call(core, "Network.loadNetworkResource",
            new { frameId = frame, url, options = new { disableCache = false, includeCredentials = false } });
        var resource = answer.RootElement.GetProperty("resource");
        if (!resource.GetProperty("success").GetBoolean() || !resource.TryGetProperty("stream", out var stream)) return null;
        var handle = stream.GetString()!;
        using var data = new MemoryStream();
        try
        {
            for (var isOver = false; !isOver;)
            {
                using var part = await Call(core, "IO.read", new { handle, size = 65_536 });
                var text = part.RootElement.GetProperty("data").GetString() ?? "";
                var isBase64 = part.RootElement.TryGetProperty("base64Encoded", out var flag) && flag.GetBoolean();
                data.Write(isBase64 ? Convert.FromBase64String(text) : System.Text.Encoding.UTF8.GetBytes(text));
                if (data.Length > MaxBytes) return null;
                isOver = part.RootElement.GetProperty("eof").GetBoolean();
            }
        }
        finally
        {
            using var _ = await Call(core, "IO.close", new { handle });
        }
        var type = resource.TryGetProperty("headers", out var headers)
            ? headers.EnumerateObject().FirstOrDefault(h => h.Name.Equals("content-type", StringComparison.OrdinalIgnoreCase)).Value : default;
        var kind = type.ValueKind == JsonValueKind.String && ImageType().Match(type.GetString()!) is { Success: true } match ? match.Value : "image/x-icon";
        return data.Length == 0 ? null : $"data:{kind};base64,{Convert.ToBase64String(data.ToArray())}";
    }

    public static async Task<JsonDocument> Call(CoreWebView2 core, string method, object parameters) =>
        JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync(method, JsonSerializer.Serialize(parameters)));

    [GeneratedRegex("^image/[a-z0-9.+-]+", RegexOptions.IgnoreCase)]
    private static partial Regex ImageType();

    /// O motor entrega vermelho, verde, azul e transparência; o WPF quer o azul primeiro.
    static byte[]? Png(byte[] pixels)
    {
        var side = (int)Math.Sqrt(pixels.Length / 4);
        if (side is < Smallest or > Largest || side * side * 4 != pixels.Length) return null;
        for (var i = 0; i < pixels.Length; i += 4) (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
        return Images.Png(BitmapSource.Create(side, side, 96, 96, PixelFormats.Bgra32, null, pixels, side * 4));
    }
}
