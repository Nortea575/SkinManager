using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using SkinManager.Core;

namespace SkinManager.Claude;

internal static class WebWallpaper
{
    internal const int MaxBytes = 512 * 1024;
    private const int MaxDepth = 48;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private const string Policy = "<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'\">";
    private static readonly HashSet<string> Elements = new(StringComparer.Ordinal)
    {
        "html", "head", "body", "title", "meta", "style", "div", "span", "main", "section", "article", "aside",
        "header", "footer", "figure", "figcaption", "p", "b", "i", "em", "strong", "small", "sub", "sup", "br", "hr",
        "h1", "h2", "h3", "h4", "h5", "h6", "ul", "ol", "li", "pre", "code", "time", "mark"
    };
    private static readonly HashSet<string> CssFunctions = new(StringComparer.OrdinalIgnoreCase)
    {
        "linear-gradient", "radial-gradient", "conic-gradient", "repeating-linear-gradient", "repeating-radial-gradient",
        "repeating-conic-gradient", "rgb", "rgba", "hsl", "hsla", "hwb", "color", "color-mix", "oklab", "oklch", "lab", "lch",
        "light-dark", "var", "calc", "min", "max", "clamp", "mod", "rem", "round", "abs", "sign", "sin", "cos", "tan",
        "sqrt", "pow", "hypot", "translate", "translateX", "translateY", "translateZ", "translate3d", "rotate", "rotate3d",
        "rotateX", "rotateY", "rotateZ", "scale", "scaleX", "scaleY", "scaleZ", "scale3d", "skew", "skewX", "skewY",
        "matrix", "matrix3d", "perspective", "cubic-bezier", "linear", "steps", "blur", "brightness", "contrast", "drop-shadow",
        "grayscale", "hue-rotate", "invert", "opacity", "saturate", "sepia", "circle", "ellipse", "inset", "polygon", "path",
        "repeat", "minmax", "fit-content", "is", "where", "not", "has", "nth-child", "nth-last-child", "nth-of-type", "nth-last-of-type"
    };

    private static InvalidDataException Invalid(string zh, string en) => new(AppLocalization.IsEnglish
        ? $"Unsupported HTML wallpaper: {en}. Use SkinManager WebWallGL to render scripted wallpapers to offline PNG or video."
        : $"不支持的 HTML 壁纸：{zh}。动态脚本壁纸请使用 SkinManager 的 WebWallGL 离线合成为 PNG 或视频。");

    private static InvalidDataException Markup() => Invalid("仅支持自包含的 HTML 和 CSS 动画，请检查标签与属性", "expected self-contained HTML and CSS animation; check tags and attributes");
    private static InvalidDataException Style() => Invalid("样式含外部资源、转义或不支持的 CSS 语法", "external resources, escapes or unsupported CSS syntax");

    // Anchored tokens only. Reconstruct every tag and encode all attribute/text values instead of filtering an HTML string.
    private static readonly Regex Tag = new(@"\G<(?<end>/)?(?<name>[A-Za-z][A-Za-z0-9]*)", RegexOptions.CultureInvariant);
    private static readonly Regex Attribute = new("""\G([A-Za-z][A-Za-z0-9_-]*)\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s"'`=<>]+))""");
    private static readonly Regex Doctype = new(@"\G<!doctype\s+html\s*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static string Parse(string html)
    {
        if (string.IsNullOrWhiteSpace(html) || html.Contains('\0')) throw Markup();
        try
        {
            if (html.Length > MaxBytes || Utf8.GetByteCount(html) > MaxBytes)
                throw Invalid("文件超过 512 KiB", "file exceeds 512 KiB");
        }
        catch (EncoderFallbackException) { throw Markup(); }

        var stack = new Stack<string>();
        var styles = new StringBuilder();
        var body = new StringBuilder();
        string? htmlAttrs = null, bodyAttrs = null;
        int index = html[0] == '\uFEFF' ? 1 : 0;
        SkipSpaces();
        var declaration = Doctype.Match(html, index);
        if (declaration.Success) index += declaration.Length;
        int count = 0;
        while (index < html.Length)
        {
            if (html.AsSpan(index).StartsWith("<!--"))
            {
                var end = html.IndexOf("-->", index + 4, StringComparison.Ordinal);
                if (end < 0) throw Markup();
                index = end + 3;
                continue;
            }
            if (html[index] != '<')
            {
                int next = html.IndexOf('<', index);
                if (next < 0) next = html.Length;
                var text = html[index..next];
                if (stack.Count == 0 || stack.Peek() != "title")
                    body.Append(WebUtility.HtmlEncode(WebUtility.HtmlDecode(text)));
                index = next;
                continue;
            }
            var tag = Tag.Match(html, index);
            if (!tag.Success) throw Markup();
            index += tag.Length;
            var name = tag.Groups["name"].Value.ToLowerInvariant();
            if (!Elements.Contains(name)) throw Markup();
            if (tag.Groups["end"].Success)
            {
                SkipSpaces();
                if (index == html.Length || html[index++] != '>' || !stack.TryPop(out var open) || open != name) throw Markup();
                if (name is not ("html" or "head" or "body" or "title" or "style")) body.Append("</").Append(name).Append('>');
                continue;
            }
            if (++count > 4096 || stack.Count >= MaxDepth || stack.TryPeek(out var parent) && parent is "title" or "style") throw Markup();
            var attrs = new Dictionary<string,string>(StringComparer.Ordinal);
            bool empty;
            while (true)
            {
                int before = index;
                SkipSpaces();
                empty = html.AsSpan(index).StartsWith("/>");
                if (empty || index < html.Length && html[index] == '>') { index += empty ? 2 : 1; break; }
                if (index == before || attrs.Count >= 32) throw Markup();
                var attr = Attribute.Match(html, index);
                if (!attr.Success) throw Markup();
                index += attr.Length;
                var value = attr.Groups[2].Success ? attr.Groups[2] : attr.Groups[3].Success ? attr.Groups[3] : attr.Groups[4];
                if (!attrs.TryAdd(attr.Groups[1].Value.ToLowerInvariant(), WebUtility.HtmlDecode(value.Value))) throw Markup();
            }
            if (name == "meta")
            {
                if (attrs.Count == 1 && string.Equals(attrs.GetValueOrDefault("charset"), "utf-8", StringComparison.OrdinalIgnoreCase)) continue;
                if (attrs.Count == 2 && string.Equals(attrs.GetValueOrDefault("name"), "viewport", StringComparison.OrdinalIgnoreCase) && attrs.ContainsKey("content")) continue;
                throw Markup();
            }
            var output = new StringBuilder();
            foreach (var (key, value) in attrs)
            {
                if (key == "type" && name == "style" && value.Equals("text/css", StringComparison.OrdinalIgnoreCase)) continue;
                if (key == "xmlns" && name == "html" && value == "http://www.w3.org/1999/xhtml") continue;
                if (key is not ("class" or "id" or "lang" or "dir" or "style" or "title" or "aria-hidden" or "role") && !key.StartsWith("data-", StringComparison.Ordinal)) throw Markup();
                output.Append(' ').Append(key).Append("=\"").Append(WebUtility.HtmlEncode(key == "style" ? Css(value) : value)).Append('"');
            }
            if (name is "br" or "hr") { body.Append('<').Append(name).Append(output).Append('>'); continue; }
            if (!empty) stack.Push(name);
            switch (name)
            {
                case "html" when htmlAttrs == null: htmlAttrs = output.ToString(); break;
                case "body" when bodyAttrs == null: bodyAttrs = output.ToString(); break;
                case "html" or "body": throw Markup();
                case "head" or "title": break;
                case "style":
                    if (empty) throw Markup();
                    int end = html.IndexOf('<', index);
                    if (end < 0 || !html.AsSpan(end).StartsWith("</style", StringComparison.OrdinalIgnoreCase)) throw Markup();
                    styles.Append("<style>").Append(Css(html[index..end])).Append("</style>");
                    index = end;
                    break;
                default:
                    body.Append('<').Append(name).Append(output).Append('>');
                    if (empty) body.Append("</").Append(name).Append('>');
                    break;
            }
        }
        if (stack.Count != 0 || styles.Length == 0 && bodyAttrs == null && string.IsNullOrWhiteSpace(body.ToString())) throw Markup();
        return $"<!doctype html><html{htmlAttrs}><head>{Policy}<meta charset=\"utf-8\"><style>html,body{{margin:0;width:100%;height:100%;overflow:hidden}}</style>{styles}</head><body{bodyAttrs}>{body}</body></html>";

        void SkipSpaces() { while (index < html.Length && char.IsWhiteSpace(html[index])) index++; }
    }

    // Only local drawing functions. Exclude escapes, resource-bearing at-rules, string URLs and image-set().
    private static string Css(string css)
    {
        if (css.AsSpan().IndexOfAny('<', '\\', '\0') >= 0) throw Style();
        var result = new StringBuilder(css.Length);
        int depth = 0;
        for (var i = 0; i < css.Length;)
        {
            int start = i;
            char c = css[i++];
            if (c == '/' && i < css.Length && css[i] == '*')
            {
                int close = css.IndexOf("*/", i + 1, StringComparison.Ordinal);
                if (close < 0) throw Style();
                i = close + 2;
                result.Append(' ');
                continue;
            }
            if (c is '\'' or '"')
            {
                int close = css.IndexOf(c, i);
                if (close < 0 || css.AsSpan(i, close - i).IndexOfAny('\n', '\r', '\f') >= 0) throw Style();
                i = close + 1;
            }
            else if (c is '@' or '-' or '_' || char.IsAsciiLetter(c))
            {
                while (i < css.Length && (char.IsAsciiLetterOrDigit(css[i]) || css[i] is '-' or '_')) i++;
                var word = css[start..i].ToLowerInvariant();
                if (c == '@')
                {
                    if (word is not ("@keyframes" or "@-webkit-keyframes" or "@media" or "@supports" or "@layer" or "@container" or "@property")) throw Style();
                }
                else if (word is "url" or "src" or "expression" or "javascript" or "-moz-binding" or "behavior" ||
                         i < css.Length && css[i] == '(' && !CssFunctions.Contains(word)) throw Style();
            }
            else if (c is '{' or '(') { if (++depth > MaxDepth) throw Style(); }
            else if (c is '}' or ')') { if (--depth < 0) throw Style(); }
            result.Append(css, start, i - start);
        }
        var safe = result.ToString();
        if (depth != 0 || safe.Contains("//", StringComparison.Ordinal) || safe.Contains("data:", StringComparison.OrdinalIgnoreCase) ||
            safe.Contains("javascript:", StringComparison.OrdinalIgnoreCase)) throw Style();
        return safe;
    }
}
