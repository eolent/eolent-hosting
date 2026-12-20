using System.Threading;
using System.Threading.Tasks;

namespace EolentHosting.Login.SignIn;

/// <summary>The mailer until the mail module is wired in: it queues nothing and says so, so the page counts a failed queue.</summary>
internal sealed class NoMailer : ICodeMailer
{
    public Task<bool> QueueAsync(string attemptKey, string email, string code, string linkUrl, CancellationToken cancellationToken) => Task.FromResult(false);
}
