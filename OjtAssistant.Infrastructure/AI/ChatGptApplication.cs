using System.Reflection;

namespace OjtAssistant.Infrastructure.AI;

internal static class ChatGptApplication
{
    public static string ProductName { get; } = typeof(ChatGptApplication).Assembly
        .GetCustomAttribute<AssemblyProductAttribute>()!.Product;
}
