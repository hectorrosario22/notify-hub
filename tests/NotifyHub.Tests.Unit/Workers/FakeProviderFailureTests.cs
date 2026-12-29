using NotifyHub.Worker.Common;

namespace NotifyHub.Tests.Unit.Workers;

public class FakeProviderFailureTests
{
    [Fact]
    public void PermanentToken_AlwaysThrows()
    {
        var recipient = $"permanent-fail-{Guid.NewGuid():N}@example.test";

        Assert.Throws<InvalidOperationException>(() => FakeProviderFailure.ThrowIfSimulated(recipient));
        Assert.Throws<InvalidOperationException>(() => FakeProviderFailure.ThrowIfSimulated(recipient));
    }

    [Fact]
    public void TransientToken_ThrowsOnceThenSucceedsUntilSuccessIsRecorded()
    {
        var recipient = $"transient-fail-{Guid.NewGuid():N}@example.test";

        Assert.Throws<InvalidOperationException>(() => FakeProviderFailure.ThrowIfSimulated(recipient));
        FakeProviderFailure.ThrowIfSimulated(recipient);
        FakeProviderFailure.RecordSuccess(recipient);

        Assert.Throws<InvalidOperationException>(() => FakeProviderFailure.ThrowIfSimulated(recipient));
        FakeProviderFailure.ThrowIfSimulated(recipient);
    }

    [Fact]
    public void NormalRecipient_DoesNotThrow()
    {
        FakeProviderFailure.ThrowIfSimulated("user@example.test");
        FakeProviderFailure.RecordSuccess("user@example.test");
    }
}
