using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Eolent.Kernel.Mail;
using Eolent.Kernel.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace EolentHosting.Login.SignIn;

/// <summary>
/// Queues the sign-in mail through the kernel's mail module (<c>IMailSender</c>): in a unit of work of its own, so the message exists only if the commit succeeds, and sent by the module's dispatcher over SMTP to the mail relay.
/// The key is made by the caller from the attempt and holds no address. A failure is reported as false and never thrown, and nothing is logged here: the module logs reason codes only.
/// </summary>
internal sealed class MailCodeMailer(IServiceScopeFactory scopes) : ICodeMailer
{
    public async Task<bool> QueueAsync(string attemptKey, string email, string code, string linkUrl, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var sender = scope.ServiceProvider.GetRequiredService<IMailSender>();
            var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var text = string.Create(CultureInfo.InvariantCulture, $"Your sign-in code is {code}.\n\nIt works for a few minutes. You can also open this link in the browser where you asked for the code and press the button:\n{linkUrl}\n\nIf you did not ask for it, ignore this message; nobody can sign in without the code.\n");
            await sender.QueueAsync(new MailMessage(attemptKey, [email], "Your sign-in code", text), cancellationToken);
            await unit.CommitAsync(cancellationToken);
            return true;
        }
#pragma warning disable CA1031 // A mail that could not be queued must not change what the person sees: it is counted by the caller.
        catch (Exception exception) when (exception is not OperationCanceledException)
#pragma warning restore CA1031
        {
            return false;
        }
    }
}
