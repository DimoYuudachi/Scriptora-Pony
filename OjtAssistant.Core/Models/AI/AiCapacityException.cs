namespace OjtAssistant.Core.Models.AI;

/// <summary>The provider reported that this individual request exceeded its input or output budget.</summary>
public sealed class AiCapacityException(string message) : Exception(message);
