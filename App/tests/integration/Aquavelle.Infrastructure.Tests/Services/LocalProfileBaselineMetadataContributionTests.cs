// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Infrastructure.Recovery;
using Innvt.Framework.Abstractions.Lifecycle;

namespace Aquavelle.Infrastructure.Tests.Services;

/// <summary>Synthetic immutable metadata, scope and sinks only; no storage or provider operation.</summary>
public sealed class LocalProfileBaselineMetadataContributionTests
{
    [Fact]
    public async Task CopiesExactValidatedBytesWithOriginalIdentitiesAndOneCachedTask()
    {
        var owner = new object();
        var manifest = Manifest();
        var scope = new SyntheticScope();
        var errors = new FailureReceiver();
        var contribution = new LocalProfileBaselineMetadataContribution(owner, manifest, scope, 1, 7);
        var expected = LocalProfileBaselineManifestCodec.Serialize(manifest, 1);
        Assert.Equal(0, scope.Checks); // Construction performs no original scope calls.
        var originalTask = contribution.StartOriginalCapture(errors);
        var capture = await originalTask;
        var output = new SyntheticSink();

        capture.CheckOriginalCurrentness();
        capture.InvokeOriginalConfidentialCopy(output);

        Assert.Same(contribution.OriginalCaptureTask, originalTask);
        Assert.Same(contribution, capture);
        Assert.Same(owner, contribution.OriginalOwnerFrame);
        Assert.Same(manifest, contribution.OriginalReference);
        Assert.Equal(OriginalBaselineContributionKind.RequiredMetadata, contribution.Kind);
        Assert.Equal(OriginalBaselineContributionMode.PrivateCopy, contribution.Mode);
        Assert.Equal(7, contribution.OutputSlot);
        Assert.Equal(expected.Length, contribution.MetadataByteLength);
        Assert.Equal(expected, Assert.Single(output.Writes));
        Assert.Same(output, contribution.OriginalOutput);
        Assert.Null(contribution.FirstFailure);
        Assert.Empty(contribution.Failures);
        Assert.Empty(errors.Received);
        Assert.Equal(3, scope.Checks);
        Assert.Equal(0, scope.Returns);
        Assert.Throws<InvalidOperationException>(() => { _ = contribution.StartOriginalCapture(new FailureReceiver()); });
        Assert.Throws<InvalidOperationException>(() => capture.InvokeOriginalConfidentialCopy(output));
        Assert.Single(output.Writes);
    }

    [Fact]
    public async Task CapturedManifestAndPrivateBytesSurviveOriginalCollectionMutation()
    {
        var entries = EmptyEntries();
        var references = new[] { new LocalProfileBaselineKeyReference("synthetic.service", "aquavelle.db.key") };
        var manifest = LocalProfileBaselineManifestCodec.Create(entries, references, 1);
        var expected = LocalProfileBaselineManifestCodec.Serialize(manifest, 1);
        var contribution = new LocalProfileBaselineMetadataContribution(new object(), manifest, new SyntheticScope(), 1, 0);
        entries[0] = new("aquavelle.db", LocalProfileBaselinePresence.Present, 1, new string('b', 64));
        references[0] = new("later.service", "aquavelle.db.key");
        Array.Fill(expected, (byte)0); // A caller's separate encoding is not the adapter's array.
        var capture = await contribution.StartOriginalCapture(new FailureReceiver());
        var output = new SyntheticSink();

        capture.InvokeOriginalConfidentialCopy(output);

        Assert.Equal(LocalProfileBaselineManifestCodec.Serialize(manifest, 1), Assert.Single(output.Writes));
        Assert.Equal(LocalProfileBaselinePresence.Absent, manifest.Entries[0].Presence);
        Assert.Equal("synthetic.service", manifest.KeyReferences[0].Service);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LaterScopeFailurePreservesOriginalTaskResultAndExactFirstWithRecorderFailure(bool recorderFails)
    {
        var first = new InvalidOperationException("Synthetic original scope failure");
        var recorder = new IOException("Synthetic recorder failure");
        var scope = new SyntheticScope { Failure = first };
        var errors = new FailureReceiver { Failure = recorderFails ? recorder : null };
        var contribution = new LocalProfileBaselineMetadataContribution(new object(), Manifest(), scope, 1, 0);
        var task = contribution.StartOriginalCapture(errors);
        var capture = await task;

        Assert.Same(contribution, capture); // The later capture scope need not exist at Start.
        Assert.Equal(0, scope.Checks);
        Assert.Same(first, Assert.Throws<InvalidOperationException>(() => capture.CheckOriginalCurrentness()));
        Assert.Same(task, contribution.OriginalCaptureTask);
        Assert.True(task.IsCompletedSuccessfully);
        Assert.Same(first, contribution.FirstFailure);
        Assert.Same(contribution, Assert.Single(errors.Received).Receiver);
        Assert.Same(first, errors.Received[0].First);
        Assert.Null(errors.Received[0].Later);
        Assert.Equal(recorderFails ? new Exception[] { first, recorder } : [first], contribution.Failures);
        Assert.Throws<NotSupportedException>(() => ((IList<Exception>)contribution.Failures).Add(new Exception()));
        Assert.Same(first, Assert.Throws<InvalidOperationException>(() => contribution.CheckOriginalCurrentness()));
        Assert.Throws<InvalidOperationException>(() => { _ = contribution.StartOriginalCapture(errors); });
        capture.ReturnOriginalBaselineReadUseOnce();
        Assert.Throws<InvalidOperationException>(() => capture.ReturnOriginalBaselineReadUseOnce());
        Assert.Null(contribution.OriginalOutput);
        Assert.Single(errors.Received);
        Assert.Equal(1, scope.Checks);
        Assert.Equal(0, scope.Returns);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SinkFirstIsThrownUnchangedAndCannotBeResentEvenWhenRecorderFails(bool recorderFails)
    {
        var first = new IOException("Synthetic uncertain sink outcome");
        var recorder = new InvalidOperationException("Synthetic recorder failure");
        var scope = new SyntheticScope();
        var errors = new FailureReceiver { Failure = recorderFails ? recorder : null };
        var contribution = new LocalProfileBaselineMetadataContribution(new object(), Manifest(), scope, 1, 0);
        var capture = await contribution.StartOriginalCapture(errors);
        var output = new SyntheticSink { Failure = first };

        Assert.Same(first, Assert.Throws<IOException>(() => capture.InvokeOriginalConfidentialCopy(output)));

        Assert.Same(output, contribution.OriginalOutput);
        Assert.Same(first, contribution.FirstFailure);
        Assert.Equal(recorderFails ? new Exception[] { first, recorder } : [first], contribution.Failures);
        Assert.Same(first, Assert.Single(errors.Received).First);
        Assert.Single(output.Writes); // The sink received bytes before throwing; no rollback is inferred.
        Assert.Same(first, Assert.Throws<IOException>(() => capture.InvokeOriginalConfidentialCopy(new SyntheticSink())));
        Assert.Same(first, Assert.Throws<IOException>(() => capture.CheckOriginalCurrentness()));
        Assert.Single(errors.Received);
        capture.ReturnOriginalBaselineReadUseOnce();
        Assert.Equal(0, scope.Returns);
        Assert.Single(output.Writes);
    }

    [Fact]
    public async Task ExpiredScopeBeforeEmissionRetainsOriginalOutputWithoutWritingOrRetrying()
    {
        var scope = new SyntheticScope();
        var errors = new FailureReceiver();
        var contribution = new LocalProfileBaselineMetadataContribution(new object(), Manifest(), scope, 1, 0);
        var capture = await contribution.StartOriginalCapture(errors);
        var first = new InvalidOperationException("Synthetic scope expired before copy");
        scope.Failure = first;
        var output = new SyntheticSink();

        Assert.Same(first, Assert.Throws<InvalidOperationException>(() => capture.InvokeOriginalConfidentialCopy(output)));

        Assert.Same(output, contribution.OriginalOutput);
        Assert.Empty(output.Writes);
        Assert.Same(first, Assert.Single(contribution.Failures));
        Assert.Same(first, Assert.Throws<InvalidOperationException>(() => capture.InvokeOriginalConfidentialCopy(output)));
        Assert.Empty(output.Writes);
        Assert.Single(errors.Received);
    }

    [Fact]
    public async Task ExpiryDuringSinkRefusesSuccessfulReturnAndPreservesAlreadyReceivedBytes()
    {
        var scope = new SyntheticScope();
        var first = new InvalidOperationException("Synthetic scope expired during copy");
        var errors = new FailureReceiver();
        var manifest = Manifest();
        var contribution = new LocalProfileBaselineMetadataContribution(new object(), manifest, scope, 1, 0);
        var capture = await contribution.StartOriginalCapture(errors);
        var output = new SyntheticSink { DuringWrite = () => scope.Failure = first };

        Assert.Same(first, Assert.Throws<InvalidOperationException>(() => capture.InvokeOriginalConfidentialCopy(output)));

        Assert.Equal(LocalProfileBaselineManifestCodec.Serialize(manifest, 1), Assert.Single(output.Writes));
        Assert.Same(first, contribution.FirstFailure);
        Assert.Same(first, Assert.Single(errors.Received).First);
        Assert.Same(first, Assert.Throws<InvalidOperationException>(() => capture.InvokeOriginalConfidentialCopy(output)));
        Assert.Single(output.Writes);
        Assert.Equal(2, scope.Checks);
    }

    [Fact]
    public async Task ExplicitCurrentnessFailurePreventsLaterEmission()
    {
        var scope = new SyntheticScope();
        var errors = new FailureReceiver();
        var contribution = new LocalProfileBaselineMetadataContribution(new object(), Manifest(), scope, 1, 0);
        var capture = await contribution.StartOriginalCapture(errors);
        var first = new IOException("Synthetic currentness failure");
        scope.Failure = first;

        Assert.Same(first, Assert.Throws<IOException>(() => capture.CheckOriginalCurrentness()));
        scope.Failure = null; // Later usability is not permission to retry this failed contribution.
        var output = new SyntheticSink();
        Assert.Same(first, Assert.Throws<IOException>(() => capture.InvokeOriginalConfidentialCopy(output)));

        Assert.Empty(output.Writes);
        Assert.Null(contribution.OriginalOutput);
        Assert.Single(errors.Received);
        Assert.Equal(1, scope.Checks);
    }

    [Fact]
    public async Task ReadUseEndsOnceWithoutReturningOrDisposingCallersScope()
    {
        var scope = new SyntheticScope();
        var contribution = new LocalProfileBaselineMetadataContribution(new object(), Manifest(), scope, 1, 0);
        var capture = await contribution.StartOriginalCapture(new FailureReceiver());

        capture.ReturnOriginalBaselineReadUseOnce();

        Assert.Throws<InvalidOperationException>(() => capture.ReturnOriginalBaselineReadUseOnce());
        Assert.Throws<InvalidOperationException>(() => capture.CheckOriginalCurrentness());
        var output = new SyntheticSink();
        Assert.Throws<InvalidOperationException>(() => capture.InvokeOriginalConfidentialCopy(output));
        Assert.Empty(output.Writes);
        Assert.Empty(contribution.Failures);
        Assert.Equal(0, scope.Checks);
        Assert.Equal(0, scope.Returns);
    }

    [Fact]
    public async Task ReentrantSinkCannotEndReadUseOrStartAnotherEmission()
    {
        var scope = new SyntheticScope();
        var contribution = new LocalProfileBaselineMetadataContribution(new object(), Manifest(), scope, 1, 0);
        var capture = await contribution.StartOriginalCapture(new FailureReceiver());
        var otherOutput = new SyntheticSink();
        var output = new SyntheticSink
        {
            DuringWrite = () =>
            {
                Assert.Throws<InvalidOperationException>(() => capture.ReturnOriginalBaselineReadUseOnce());
                Assert.Throws<InvalidOperationException>(() => capture.InvokeOriginalConfidentialCopy(otherOutput));
            }
        };

        capture.InvokeOriginalConfidentialCopy(output);
        capture.CheckOriginalCurrentness();
        capture.ReturnOriginalBaselineReadUseOnce();

        Assert.Single(output.Writes);
        Assert.Empty(otherOutput.Writes);
        Assert.Empty(contribution.Failures);
        Assert.Equal(0, scope.Returns);
    }

    [Fact]
    public async Task ReentrantCurrentnessScopeCannotEndOrReenterReadUse()
    {
        var scope = new SyntheticScope();
        var contribution = new LocalProfileBaselineMetadataContribution(new object(), Manifest(), scope, 1, 0);
        var capture = await contribution.StartOriginalCapture(new FailureReceiver());
        scope.DuringCheck = () =>
        {
            Assert.Throws<InvalidOperationException>(() => contribution.ReturnOriginalBaselineReadUseOnce());
            Assert.Throws<InvalidOperationException>(() => contribution.CheckOriginalCurrentness());
            Assert.True(contribution.OriginalCaptureTask.IsCompletedSuccessfully);
        };

        capture.CheckOriginalCurrentness();
        scope.DuringCheck = null;
        capture.CheckOriginalCurrentness();

        Assert.Same(contribution, capture);
        Assert.Empty(contribution.Failures);
        Assert.Equal(2, scope.Checks);
    }

    [Fact]
    public async Task RetainInPlaceVerificationIsExplicitlyUnsupported()
    {
        var scope = new SyntheticScope();
        var contribution = new LocalProfileBaselineMetadataContribution(new object(), Manifest(), scope, 1, 0);
        var capture = await contribution.StartOriginalCapture(new FailureReceiver());

        Assert.Throws<NotSupportedException>(() => capture.VerifyOriginalRetainedRecovery());

        Assert.Equal(OriginalBaselineContributionMode.PrivateCopy, contribution.Mode);
        Assert.Empty(contribution.Failures);
        Assert.Equal(0, scope.Checks);
        Assert.Equal(0, scope.Returns);
    }

    [Theory]
    [InlineData("owner")]
    [InlineData("manifest")]
    [InlineData("scope")]
    [InlineData("slot")]
    [InlineData("zero-budget")]
    [InlineData("payload-budget")]
    public void InvalidConstructionRefusesWithoutCallingOriginalScope(string scenario)
    {
        var scope = new SyntheticScope();
        var manifest = Manifest();
        if (scenario == "payload-budget")
        {
            var entries = EmptyEntries();
            entries[0] = new("aquavelle.db", LocalProfileBaselinePresence.Present, 2, new string('a', 64));
            manifest = LocalProfileBaselineManifestCodec.Create(entries, [], 2);
        }
        var error = Record.Exception(() => new LocalProfileBaselineMetadataContribution(
            scenario == "owner" ? null! : new object(), scenario == "manifest" ? null! : manifest,
            scenario == "scope" ? null! : scope, scenario == "zero-budget" ? 0 : 1, scenario == "slot" ? -1 : 0));

        Assert.NotNull(error);
        if (scenario is "owner" or "manifest" or "scope") Assert.IsType<ArgumentNullException>(error);
        else if (scenario == "slot") Assert.IsType<ArgumentOutOfRangeException>(error);
        else if (scenario == "payload-budget") Assert.IsType<InvalidDataException>(error);
        else Assert.IsType<ArgumentOutOfRangeException>(error);
        Assert.Equal(0, scope.Checks);
        Assert.Equal(0, scope.Returns);
    }

    [Fact]
    public async Task MissingFailureReceiverAndUnstartedReadsDoNotEnterOriginalScope()
    {
        var scope = new SyntheticScope();
        var contribution = new LocalProfileBaselineMetadataContribution(new object(), Manifest(), scope, 1, 0);
        var output = new SyntheticSink();

        Assert.Throws<ArgumentNullException>(() => { _ = contribution.StartOriginalCapture(null!); });
        Assert.Throws<InvalidOperationException>(() => contribution.CheckOriginalCurrentness());
        Assert.Throws<InvalidOperationException>(() => contribution.InvokeOriginalConfidentialCopy(output));
        Assert.Throws<InvalidOperationException>(() => contribution.ReturnOriginalBaselineReadUseOnce());
        Assert.Equal(0, scope.Checks);
        Assert.False(contribution.OriginalCaptureTask.IsCompleted);
        Assert.Empty(output.Writes);

        Assert.Same(contribution, await contribution.StartOriginalCapture(new FailureReceiver()));
    }

    [Fact]
    public async Task LargeValidMetadataIsPassedExactlyWithoutInventingSinkChunkLimits()
    {
        var entries = EmptyEntries();
        for (var index = 0; index < 512; index++)
            entries.Add(new($"connected-drafts/{index:x64}-{new string('b', 64)}.draft",
                LocalProfileBaselinePresence.Absent, null, null));
        var manifest = LocalProfileBaselineManifestCodec.Create(entries, [], 1);
        var expected = LocalProfileBaselineManifestCodec.Serialize(manifest, 1);
        Assert.InRange(expected.Length, 65537, LocalProfileBaselineManifestCodec.MaximumMetadataBytes);
        var scope = new SyntheticScope();
        var contribution = new LocalProfileBaselineMetadataContribution(new object(), manifest, scope, 1, 0);
        var capture = await contribution.StartOriginalCapture(new FailureReceiver());
        var output = new SyntheticSink();

        capture.InvokeOriginalConfidentialCopy(output);

        Assert.Equal(expected, Assert.Single(output.Writes));
        Assert.Equal(expected.Length, contribution.MetadataByteLength);
        Assert.Equal(2, scope.Checks);
        Assert.Empty(contribution.Failures);
    }

    private static LocalProfileBaselineManifest Manifest() =>
        LocalProfileBaselineManifestCodec.Create(EmptyEntries(), [], 1);
    private static List<LocalProfileBaselineEntry> EmptyEntries() =>
        [new("aquavelle.db", LocalProfileBaselinePresence.Absent, null, null),
         new("language.json", LocalProfileBaselinePresence.Absent, null, null),
         new("language.json.aqpack.json", LocalProfileBaselinePresence.Absent, null, null),
         new("presentation.json", LocalProfileBaselinePresence.Absent, null, null),
         new("gateway.json", LocalProfileBaselinePresence.Absent, null, null)];

    private sealed class SyntheticScope : IOriginalBaselineConsistencyScope
    {
        public object OriginalOwnerFrame { get; } = new();
        public Exception? Failure { get; set; }
        public Action? DuringCheck { get; set; }
        public int Checks { get; private set; }
        public int Returns { get; private set; }
        public void CheckOriginalContinuingScope()
        {
            Checks++;
            DuringCheck?.Invoke();
            if (Failure is { } failure) throw failure;
        }
        public void InvokeOriginalConsistentCapture(Action sameSynchronousCapture) =>
            throw new InvalidOperationException("The metadata adapter must not manufacture a consistency loan.");
        public void InvokeOriginalBeforeMigrationCheck(Action sameSynchronousVerification) =>
            throw new InvalidOperationException("The metadata adapter must not enter migration.");
        public void ReturnOriginalBaselineReadUseOnce() => Returns++;
    }
    private sealed class SyntheticSink : IOriginalBaselineByteSink
    {
        public List<byte[]> Writes { get; } = [];
        public Action? DuringWrite { get; init; }
        public Exception? Failure { get; init; }
        public void WriteOriginalBytes(ReadOnlySpan<byte> exactBorrowedPrefix)
        {
            Writes.Add(exactBorrowedPrefix.ToArray());
            DuringWrite?.Invoke();
            if (Failure is { } failure) throw failure;
        }
    }
    private sealed class FailureReceiver : IOriginalBaselineFailureReceiver
    {
        public List<(object Receiver, Exception First, Exception? Later)> Received { get; } = [];
        public Exception? Failure { get; init; }
        public void ReceiveOriginalFailure(object actualOperationReceiver, Exception originalFirst, Exception? actualLater)
        {
            Received.Add((actualOperationReceiver, originalFirst, actualLater));
            if (Failure is { } failure) throw failure;
        }
    }
}
