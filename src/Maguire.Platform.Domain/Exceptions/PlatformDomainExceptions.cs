namespace Maguire.Platform.Domain.Exceptions;

public abstract class PlatformDomainException(string message, Exception? innerException = null)
    : Exception(message, innerException);

public sealed class PlatformUnauthorizedException(string message)
    : PlatformDomainException(message);

public sealed class PlatformForbiddenException(string message)
    : PlatformDomainException(message);

public sealed class PlatformNotFoundException(string message)
    : PlatformDomainException(message);

public sealed class PlatformConflictException(string message)
    : PlatformDomainException(message);

public sealed class PlatformValidationException(string message)
    : PlatformDomainException(message);

public sealed class PlatformPayloadTooLargeException(string message)
    : PlatformDomainException(message);

public sealed class PlatformRateLimitedException(string message)
    : PlatformDomainException(message);

public sealed class PlatformServiceUnavailableException(string message)
    : PlatformDomainException(message);
