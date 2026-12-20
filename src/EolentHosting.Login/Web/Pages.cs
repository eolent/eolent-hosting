using System.Net;
using System.Text;

namespace EolentHosting.Login.Web;

/// <summary>The pages, as plain HTML with no script (so the content security policy can forbid all of it). Everything that comes from outside is encoded. English only for now.</summary>
internal static class Pages
{
    public static string Start(SignIn.SignInContext context, string? notice = null)
        => Layout("Sign in", $"""
            <h1>Sign in</h1>
            {Notice(notice)}
            <p>Enter your e-mail address. We send you a code and a link; no password is needed.</p>
            <form method="post" action="/start">
              <input type="hidden" name="kind" value="{Enc(Kind(context))}">
              <input type="hidden" name="value" value="{Enc(context.Value)}">
              <label>E-mail address<br><input type="email" name="email" autocomplete="email" required autofocus maxlength="254"></label>
              <button type="submit">Send the code</button>
            </form>
            """);

    public static string Code(string? notice = null)
        => Layout("Enter the code", $"""
            <h1>Check your e-mail</h1>
            {Notice(notice ?? "If the address can sign in, a message with a code is on its way.")}
            <form method="post" action="/code">
              <label>Code<br><input name="code" inputmode="numeric" autocomplete="one-time-code" required autofocus maxlength="12"></label>
              <button type="submit">Sign in</button>
            </form>
            <p class="small">You can also open the link in the message, in this browser. <a href="/">Start again</a></p>
            """);

    public static string Link(string linkToken)
        => Layout("Confirm", $"""
            <h1>Finish signing in</h1>
            <p>You asked for a code in this browser. Press the button to finish.</p>
            <form method="post" action="/confirm">
              <input type="hidden" name="l" value="{Enc(linkToken)}">
              <button type="submit">Sign in</button>
            </form>
            """);

    public static string LinkForeign()
        => Layout("Open the link in the same browser", """
            <h1>Open the link in the browser where you asked</h1>
            <p>This link only works in the browser in which you asked for the code, and while the code is valid. Go back to that browser, or <a href="/">start again</a>.</p>
            """);

    public static string Done()
        => Layout("Signed in", "<h1>You are signed in</h1><p>You can close this tab.</p>");

    public static string Device(string userCode, string clientName)
        => Layout("Approve the command line", $"""
            <h1>Approve this sign-in?</h1>
            <p>The application <strong>{Enc(clientName)}</strong> asks to sign in as you. The code it shows is <strong>{Enc(userCode)}</strong>. Approve only if it is the same.</p>
            <form method="post" action="/device/approve">
              <input type="hidden" name="user_code" value="{Enc(userCode)}">
              <button type="submit" name="decision" value="approve">Approve</button>
              <button type="submit" name="decision" value="deny">Deny</button>
            </form>
            """);

    public static string DeviceAsk()
        => Layout("Sign in on your computer", """
            <h1>Sign in on your computer</h1>
            <form method="get" action="/device">
              <label>Code shown by the command line<br><input name="user_code" required autofocus maxlength="32" autocomplete="off"></label>
              <button type="submit">Continue</button>
            </form>
            """);

    public static string DeviceDone(bool approved)
        => Layout("Done", approved ? "<h1>Approved</h1><p>Return to your computer; it signs in now.</p>" : "<h1>Denied</h1><p>Nothing was approved.</p>");

    public static string Error(string title, string text)
        => Layout(title, $"<h1>{Enc(title)}</h1><p>{Enc(text)}</p><p><a href=\"/\">Start again</a></p>");

    private static string Notice(string? text) => string.IsNullOrEmpty(text) ? string.Empty : $"<p class=\"notice\">{Enc(text)}</p>";

    private static string Kind(SignIn.SignInContext context) => context.Kind switch
    {
        SignIn.ContextKind.AuthRequest => "auth",
        SignIn.ContextKind.Device => "device",
        _ => "none",
    };

    private static string Enc(string? text) => WebUtility.HtmlEncode(text ?? string.Empty);

    private static string Layout(string title, string body)
    {
        var page = new StringBuilder();
        page.Append("<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"><meta name=\"robots\" content=\"noindex\">")
            .Append("<title>").Append(Enc(title)).Append("</title>")
            .Append("<style>body{font:16px system-ui,sans-serif;max-width:26rem;margin:4rem auto;padding:0 1rem;color:#1b1b1b}input{width:100%;padding:.6rem;margin:.3rem 0 1rem;box-sizing:border-box}button{padding:.6rem 1.2rem;margin-right:.5rem}.notice{background:#eef;padding:.6rem}.small{font-size:.85rem;color:#555}</style>")
            .Append("</head><body>").Append(body).Append("</body></html>");
        return page.ToString();
    }
}
