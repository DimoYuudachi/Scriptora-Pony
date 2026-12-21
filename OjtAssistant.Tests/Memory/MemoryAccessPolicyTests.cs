using OjtAssistant.Application.Services.Memory;
using OjtAssistant.Core.Models.Memory;
using Xunit;

namespace OjtAssistant.Tests.Memory;

public sealed class MemoryAccessPolicyTests
{
    private readonly MemoryAccessPolicy _policy =
        new();

    private readonly MemoryScope _scope =
        new("user001", "ojt");

    private MemoryContextRequest CreateRequest()
    {
        return new MemoryContextRequest
        {
            Scope = _scope,

            TaskDescription = "週次報告書の作成",

            MaximumSensitivity =
                MemorySensitivity.Confidential
        };
    }

    private MemoryEntry CreateEntry()
    {
        return new MemoryEntry
        {
            Scope = _scope,

            Title = "記載ルール",

            Content = "事実のみを記載する。",

            Status = MemoryStatus.Confirmed,

            Sensitivity = MemorySensitivity.Internal
        };
    }

    [Fact]
    public void CanUse_AcceptsConfirmedMemory()
    {
        Assert.True(_policy.CanUse(
            CreateEntry(),
            CreateRequest()));
    }

    [Theory]
    [InlineData(MemoryStatus.PendingReview)]
    [InlineData(MemoryStatus.Archived)]
    [InlineData(MemoryStatus.Rejected)]
    public void CanUse_RejectsUnconfirmedMemory(
        MemoryStatus status)
    {
        var entry = CreateEntry() with
        {
            Status = status
        };

        Assert.False(_policy.CanUse(
            entry,
            CreateRequest()));
    }

    [Fact]
    public void CanUse_RejectsDifferentUser()
    {
        var entry = CreateEntry() with
        {
            Scope = new MemoryScope(
                "user002", "ojt")
        };

        Assert.False(_policy.CanUse(
            entry,
            CreateRequest()));
    }

    [Fact]
    public void CanUse_RejectsDifferentWorkspace()
    {
        var entry = CreateEntry() with
        {
            Scope = new MemoryScope(
                "user001", "report")
        };

        Assert.False(_policy.CanUse(
            entry,
            CreateRequest()));
    }

    [Fact]
    public void CanUse_AcceptsSharedMemory()
    {
        var entry = CreateEntry() with
        {
            Scope = new MemoryScope(
                "user001", "shared")
        };

        Assert.True(_policy.CanUse(
            entry,
            CreateRequest()));
    }

    [Fact]
    public void CanUse_RejectsDisabledSharedMemory()
    {
        var entry = CreateEntry() with
        {
            Scope = new MemoryScope(
                "user001", "shared")
        };

        var request = CreateRequest() with
        {
            IncludeSharedMemory = false
        };

        Assert.False(_policy.CanUse(
            entry, request));
    }

    [Fact]
    public void ValidateRequest_RejectsUnauthorizedExternalAi()
    {
        var request = CreateRequest() with
        {
            ProcessingMode =
                MemoryProcessingMode.ExternalAi
        };

        Assert.Throws<UnauthorizedAccessException>(
            () => _policy.ValidateRequest(request));
    }

    [Theory]
    [InlineData(MemorySensitivity.Public, true)]
    [InlineData(MemorySensitivity.Internal, true)]
    [InlineData(MemorySensitivity.Confidential, true)]
    [InlineData(MemorySensitivity.Restricted, true)]
    public void CanUse_AppliesExternalSensitivityPolicy(
        MemorySensitivity sensitivity,
        bool expected)
    {
        var entry = CreateEntry() with
        {
            Sensitivity = sensitivity
        };

        var request = CreateRequest() with
        {
            ProcessingMode =
                MemoryProcessingMode.ExternalAi,

            AllowExternalProcessing = true,

            MaximumSensitivity =
                MemorySensitivity.Restricted
        };

        Assert.Equal(expected,
            _policy.CanUse(entry, request));
    }

    [Fact]
    public void CanUse_AllowsLegacyRestrictedLocalMemory()
    {
        var entry = CreateEntry() with
        {
            Sensitivity =
                MemorySensitivity.Restricted
        };

        var request = CreateRequest() with
        {
            MaximumSensitivity =
                MemorySensitivity.Restricted
        };

        Assert.True(_policy.CanUse(
            entry, request));
    }

    [Fact]
    public void CanUse_IgnoresLegacyMaximumSensitivity()
    {
        var request = CreateRequest() with
        {
            MaximumSensitivity =
                MemorySensitivity.Public
        };

        Assert.True(_policy.CanUse(
            CreateEntry(), request));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1001)]
    public void ValidateRequest_RejectsInvalidEntryLimit(
        int maximumEntries)
    {
        var request = CreateRequest() with
        {
            MaximumEntries = maximumEntries
        };

        Assert.Throws<ArgumentOutOfRangeException>(
            () => _policy.ValidateRequest(request));
    }
}
