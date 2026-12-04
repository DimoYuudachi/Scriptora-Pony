namespace OjtAssistant.Infrastructure.AI;

/// <summary>Non-secret client/account mapping retained after local sign-out.</summary>
public sealed record ChatGptRegistration(string ClientId, string Subject, string? Email);
