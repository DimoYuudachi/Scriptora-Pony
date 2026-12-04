using OjtAssistant.Core.Models.Memory;
using Xunit;

namespace OjtAssistant.Tests.Memory;

public sealed class MemoryScopeTests
{
    [Fact]
    public void Constructor_AcceptsValidIdentifiers()
    {
        var scope = new MemoryScope(
            "user001",
            "ojt-report");

        Assert.Equal("user001", scope.UserId);

        Assert.Equal(
            "ojt-report",
            scope.WorkspaceId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("../other-user")]
    [InlineData("user/other")]
    [InlineData("user\\other")]
    [InlineData("C:\\Users")]
    [InlineData("USER001")]
    public void Constructor_RejectsInvalidUserId(
        string userId)
    {
        Assert.ThrowsAny<ArgumentException>(
            () => new MemoryScope(
                userId,
                "workspace"));
    }

    [Fact]
    public void Constructor_RejectsInvalidWorkspaceId()
    {
        Assert.ThrowsAny<ArgumentException>(
            () => new MemoryScope(
                "user001",
                "../private"));
    }

    [Fact]
    public void Equality_MatchesSameScope()
    {
        var first = new MemoryScope(
            "user001", "ojt");

        var second = new MemoryScope(
            "user001", "ojt");

        Assert.Equal(first, second);
    }

    [Fact]
    public void Equality_DistinguishesDifferentUsers()
    {
        var first = new MemoryScope(
            "user001", "ojt");

        var second = new MemoryScope(
            "user002", "ojt");

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void Equality_DistinguishesWorkspaces()
    {
        var first = new MemoryScope(
            "user001", "ojt");

        var second = new MemoryScope(
            "user001", "report");

        Assert.NotEqual(first, second);
    }
}
