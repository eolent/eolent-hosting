using System.Threading;
using System.Threading.Tasks;

namespace EolentHosting.Login.SignIn;

/// <summary>Hands the sign-in mail (the code and the link) to the mail queue. It returns false when it could not queue it; it never throws and logs no address, subject or body.</summary>
public interface ICodeMailer
{
    /// <summary>Queues the mail. <paramref name="attemptKey"/> is the idempotency key: it is made from the attempt and holds no address.</summary>
    Task<bool> QueueAsync(string attemptKey, string email, string code, string linkUrl, CancellationToken cancellationToken);
}
