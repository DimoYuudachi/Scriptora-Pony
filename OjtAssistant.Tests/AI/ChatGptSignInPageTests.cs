using System.Reflection;
using OjtAssistant.Infrastructure.AI;
using Xunit;

namespace OjtAssistant.Tests.AI;

public sealed class ChatGptSignInPageTests
{
    private static string Page(bool success, string message) =>
        (string)typeof(ChatGptSignInService).GetMethod("BuildResultPage",
            BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [success, message])!;

    [Fact]
    public void SuccessPageUsesCurrentAppNameAndReplacesCallbackQuery()
    {
        var html = Page(true, "unused");
        Assert.Contains("Scriptora Pony", html);
        Assert.Contains("ログインが完了しました", html);
        Assert.Contains("history.replaceState(null, \"\", \"/auth/complete\")", html);
        Assert.DoesNotContain("OJT Assistant", html);
    }

    [Fact]
    public void FailurePageEscapesMessage()
    {
        var html = Page(false, "<script>alert(1)</script>");
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", html);
        Assert.DoesNotContain("<script>alert(1)</script>", html);
        Assert.Contains("ログインを完了できませんでした", html);
    }
}
