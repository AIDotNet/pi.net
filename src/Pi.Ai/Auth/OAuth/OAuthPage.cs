using System.Text;
using System.Web;
using Pi.Ai.Utils;

namespace Pi.Ai.Auth.OAuth;

/// <summary>OAuth 回执页文案（字段均会做 HTML 转义）。对应 TS <c>OAuthPageOptions</c>。</summary>
public sealed record OAuthPageOptions(string Title, string Heading, string Message, string? Details = null);

/// <summary>
/// OAuth 浏览器回执页（登录成功/失败）。对应 TS <c>oauthPageHtml</c>/<c>oauthSuccessHtml</c>/
/// <c>oauthErrorHtml</c>（utils/oauth-page.ts），含 pi 彩色 logo SVG 与系统明暗主题自适应。
/// </summary>
public static class OAuthPage
{
    private const string LogoSvg =
        "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 800 800\" aria-hidden=\"true\">" +
        "<path fill=\"#F09082\" d=\"M165.29 165.29H517.36V400H400V282.65H165.29Z\"/>" +
        "<path fill=\"#4D9ABF\" d=\"M165.29 282.65H282.65V400H400V517.36H282.65V634.72H165.29Z\"/>" +
        "<path fill=\"#F1BE58\" d=\"M517.36 400H634.72V634.72H517.36Z\"/></svg>";

    /// <summary>
    /// 页面唯一的内联样式表（随系统浅色/深色自适应），精确对应 <c>&lt;style&gt;</c> 标签内容，
    /// 便于发送 CSP hash。对应 TS <c>OAUTH_PAGE_STYLE</c>。
    /// </summary>
    public const string Style = """

    :root {
      --text: #18181b;
      --text-dim: #52525b;
      --page-bg: #fafafa;
      --font-sans: ui-sans-serif, system-ui, -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, "Helvetica Neue", Arial, "Noto Sans", sans-serif, "Apple Color Emoji", "Segoe UI Emoji", "Segoe UI Symbol", "Noto Color Emoji";
      --font-mono: ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, "Liberation Mono", "Courier New", monospace;
    }
    @media (prefers-color-scheme: dark) {
      :root {
        --text: #fafafa;
        --text-dim: #a1a1aa;
        --page-bg: #09090b;
      }
    }
    * { box-sizing: border-box; }
    html { color-scheme: light dark; }
    body {
      margin: 0;
      min-height: 100vh;
      display: flex;
      align-items: center;
      justify-content: center;
      padding: 24px;
      background: var(--page-bg);
      color: var(--text);
      font-family: var(--font-sans);
      text-align: center;
    }
    main {
      width: 100%;
      max-width: 560px;
      display: flex;
      flex-direction: column;
      align-items: center;
      justify-content: center;
    }
    .logo {
      width: 72px;
      height: 72px;
      display: block;
      margin-bottom: 24px;
    }
    h1 {
      margin: 0 0 10px;
      font-size: 28px;
      line-height: 1.15;
      font-weight: 650;
      color: var(--text);
    }
    p {
      margin: 0;
      line-height: 1.7;
      color: var(--text-dim);
      font-size: 15px;
    }
    .details {
      margin-top: 16px;
      font-family: var(--font-mono);
      font-size: 13px;
      color: var(--text-dim);
      white-space: pre-wrap;
      word-break: break-word;
    }
  
""";

    public static string PageHtml(OAuthPageOptions options)
    {
        var escapedDetails = options.Details is not null ? HttpUtility.HtmlEncode(options.Details) : null;
        return $$"""
<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1" />
  <meta name="color-scheme" content="light dark" />
  <title>{{HttpUtility.HtmlEncode(options.Title)}}</title>
  <style>{{Style}}</style>
</head>
<body>
  <main>
    <div class="logo">{{LogoSvg}}</div>
    <h1>{{HttpUtility.HtmlEncode(options.Heading)}}</h1>
    <p>{{HttpUtility.HtmlEncode(options.Message)}}</p>
    {{(escapedDetails is null ? "" : $"<div class=\"details\">{escapedDetails}</div>")}}
  </main>
</body>
</html>
""";
    }

    public static string SuccessHtml(string message)
        => PageHtml(new OAuthPageOptions("Authentication successful", "Authentication successful", message));

    public static string ErrorHtml(string message, string? details = null)
        => PageHtml(new OAuthPageOptions("Authentication failed", "Authentication failed", message, details));
}
