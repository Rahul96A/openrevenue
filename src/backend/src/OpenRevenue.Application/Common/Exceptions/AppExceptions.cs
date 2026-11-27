namespace OpenRevenue.Application.Common.Exceptions;

/// <summary>Base for expected, user-facing failures. Mapped to RFC 7807 problem details by the API.</summary>
public abstract class AppException(string message) : Exception(message);

public sealed class NotFoundException(string resource, object key)
    : AppException($"{resource} '{key}' was not found.");

public sealed class UnauthorizedException(string message = "Invalid credentials.") : AppException(message);

public sealed class ForbiddenException(string message = "You do not have access to this resource.") : AppException(message);

/// <summary>A business rule was violated (e.g. a discount guardrail). Maps to HTTP 422.</summary>
public sealed class BusinessRuleException(string code, string message) : AppException(message)
{
    public string Code { get; } = code;
}

/// <summary>The resource existed but is no longer available (e.g. an expired quote link). Maps to HTTP 410.</summary>
public sealed class GoneException(string message) : AppException(message);
