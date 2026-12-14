using System.Text.Json;
using LalaTrainer.Core;

namespace LalaLabs;

internal enum OperationFailureSeverity { Notice, Warning, Error }

internal static class OperationFailure
{
    internal static OperationFailureSeverity Severity(Exception exception)
    {
        if (exception is AggregateException aggregate)
            return aggregate.InnerExceptions.Count == 0 ? OperationFailureSeverity.Error
                : aggregate.InnerExceptions.Select(Severity).Max();
        return exception switch
        {
            UserNoticeException or AnimationSafetyException or ModInstallMissingException
                or ExpressEditConflictException or InvalidDataException or NotSupportedException
                or OperationCanceledException or JsonException => OperationFailureSeverity.Notice,
            IOException or UnauthorizedAccessException => OperationFailureSeverity.Warning,
            _ => OperationFailureSeverity.Error,
        };
    }
}
