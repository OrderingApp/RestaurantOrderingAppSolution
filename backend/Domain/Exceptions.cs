namespace Domain;

/// <summary>A request breaks a business rule. Mapped to HTTP 400.</summary>
public class BusinessRuleException(string message) : Exception(message);

/// <summary>A referenced entity does not exist. Mapped to HTTP 404.</summary>
public class NotFoundException(string message) : Exception(message);

/// <summary>The request conflicts with the current state. Mapped to HTTP 409.</summary>
public class ConflictException(string message) : Exception(message);
