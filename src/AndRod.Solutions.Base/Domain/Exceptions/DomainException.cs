namespace AndRod.Solutions.Base.Domain.Exceptions;

/// <summary>
/// Base class for exceptions that represent a violation of domain logic.
/// </summary>
public abstract class DomainException : Exception
{
    private DomainException() { }

    protected DomainException(string message)
        : base(message) { }

    protected DomainException(string message, Exception innerException)
        : base(message, innerException) { }
}
