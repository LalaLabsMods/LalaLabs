namespace LalaTrainer.Core;

// Expected validation feedback follows the normal notification path, without an error log.
public class UserNoticeException : InvalidOperationException
{
    public UserNoticeException(string message) : base(message) { }
    public UserNoticeException(string message, Exception inner) : base(message, inner) { }
}
