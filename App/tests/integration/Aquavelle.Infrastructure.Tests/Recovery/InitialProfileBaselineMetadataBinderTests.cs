// SPDX-License-Identifier: MPL-2.0
using Aquavelle.Infrastructure.Recovery;
using Innvt.Framework.Abstractions.Lifecycle;

namespace Aquavelle.Infrastructure.Tests.Recovery;

// Synthetic source scenarios, UNRUN. These doubles supply no native or storage authority.
public sealed class InitialProfileBaselineMetadataBinderTests
{
    [Fact]
    public void ActualAdditionalBinderAppendsOneRetainedContributionAfterExistingProviderEntries()
    {
        var fixture = new Fixture(); var before = new object(); fixture.Sink.Order.Add(before);
        var binder = fixture.Create(); binder.BindOriginalExistingContributions(fixture.Census, fixture.Roster, fixture.Sink);
        Assert.Same(before, fixture.Sink.Order[0]); Assert.Same(binder.Contribution, fixture.Sink.Order[1]);
        Assert.Same(fixture.Census, binder.OriginalCensus); Assert.Same(fixture.Roster, binder.OriginalRoster);
        Assert.Same(fixture.Sink, binder.OriginalSink); Assert.Same(fixture.Roster.Owner, binder.OriginalBaselineOwner);
        Assert.Equal((ulong)9, binder.OriginalBindingVersion); Assert.Equal(7, binder.OriginalStorageMemberCount);
        Assert.True(binder.OriginalBaselineOwnerReceived); Assert.True(binder.OriginalBindingVersionReceived);
        Assert.True(binder.OriginalStorageMemberCountReceived); Assert.True(binder.ContributionConstructionReturned);
        Assert.True(binder.ContributionReceptionReturned); Assert.Same(fixture.MetadataOwner, binder.Contribution!.OriginalOwnerFrame);
        Assert.Equal(1000, binder.Contribution.OutputSlot); Assert.False(binder.Contribution.OriginalCaptureTask.IsCompleted);
        Assert.Null(binder.Contribution.OriginalSealedPlan); Assert.Null(binder.Contribution.InitialSnapshot);
        Assert.Equal(0, fixture.Scope.Calls); Assert.Equal(0, fixture.Census.Calls); Assert.Null(binder.FirstFailure);
        Assert.Equal(1, binder.SelectedCopiedMemberFactsLimits.MaximumMetadataPhases);
        Assert.Equal(16, binder.SelectedCopiedMemberFactsLimits.MaximumRequestsPerMetadataPhase);
    }

    [Fact]
    public void RefusedReceptionRetainsTheSameContributionAndOriginalRawFailureWithoutReplay()
    {
        var fixture = new Fixture(); var first = new IOException("same original contribution sink failure");
        fixture.Sink.Failure = first; var binder = fixture.Create();
        Assert.Same(first, Assert.Throws<IOException>(() => binder.BindOriginalExistingContributions(fixture.Census, fixture.Roster, fixture.Sink)));
        Assert.True(binder.ContributionConstructionReturned); Assert.True(binder.ContributionReceptionEntered);
        Assert.False(binder.ContributionReceptionReturned); Assert.Same(binder.Contribution, fixture.Sink.Order[0]);
        Assert.Same(first, binder.FirstFailure); Assert.Null(binder.LaterFailure);
        Assert.Throws<InvalidOperationException>(() => binder.BindOriginalExistingContributions(fixture.Census, fixture.Roster, fixture.Sink));
        Assert.Single(fixture.Sink.Order); Assert.Same(first, binder.FirstFailure);
    }

    [Fact]
    public void SwallowedReentryStaysFirstBeforeTheSameSinkLaterFailure()
    {
        var fixture = new Fixture(); var binder = fixture.Create(); Exception? reentry = null;
        var later = new IOException("same sink after swallowed callback refusal");
        fixture.Sink.OnReceive = () => reentry = Assert.Throws<InvalidOperationException>(
            () => binder.BindOriginalExistingContributions(fixture.Census, fixture.Roster, fixture.Sink));
        fixture.Sink.Failure = later;
        Assert.Same(Assert.Throws<InvalidOperationException>(() => binder.BindOriginalExistingContributions(fixture.Census, fixture.Roster, fixture.Sink)), reentry);
        Assert.Same(reentry, binder.FirstFailure); Assert.Same(later, binder.LaterFailure);
        Assert.True(binder.ContributionReceptionEntered); Assert.False(binder.ContributionReceptionReturned);
        Assert.Single(fixture.Sink.Order);
    }

    [Fact]
    public void ChangedActualRosterAfterConstructionCannotPublishTheReturnedContribution()
    {
        var fixture = new Fixture(); fixture.Roster.ReplaceOwnerOnSecondRead = true; var binder = fixture.Create();
        Assert.Throws<InvalidOperationException>(() => binder.BindOriginalExistingContributions(fixture.Census, fixture.Roster, fixture.Sink));
        Assert.Same(fixture.Roster.Owner, binder.OriginalBaselineOwner); Assert.True(binder.ContributionConstructionReturned);
        Assert.NotNull(binder.Contribution); Assert.False(binder.ContributionReceptionEntered); Assert.Empty(fixture.Sink.Order);
        Assert.NotNull(binder.FirstFailure);
    }

    [Fact]
    public void ThrowingOriginalVersionGetterRetainsItsActualReceiverAndReceivedPrefix()
    {
        var fixture = new Fixture(); var first = new IOException("actual roster version getter");
        fixture.Roster.VersionFailure = first; var binder = fixture.Create();
        Assert.Same(first, Assert.Throws<IOException>(() => binder.BindOriginalExistingContributions(fixture.Census, fixture.Roster, fixture.Sink)));
        Assert.Same(fixture.Roster, binder.OriginalRoster); Assert.True(binder.OriginalBaselineOwnerReceived);
        Assert.False(binder.OriginalBindingVersionReceived); Assert.False(binder.OriginalStorageMemberCountReceived);
        Assert.False(binder.ContributionConstructionEntered); Assert.Empty(fixture.Sink.Order);
        Assert.Same(first, binder.FirstFailure);
    }

    [Theory]
    [InlineData(0, 16)] [InlineData(1, 6)]
    public void MissingOrUnfundedSelectedMetadataCapacityRefusesInertly(int phases, int requests)
    {
        var fixture = new Fixture();
        Assert.Throws<ArgumentOutOfRangeException>(() => fixture.Create(new(phases, requests)));
        Assert.Equal(0, fixture.Roster.OwnerReads); Assert.Empty(fixture.Sink.Order);
        Assert.Equal(0, fixture.Scope.Calls); Assert.Equal(0, fixture.Census.Calls);
    }

    [Theory]
    [InlineData("owner", 1, 1)] [InlineData("version", 2, 1)] [InlineData("count", 2, 2)]
    public void SwallowedPostConstructorGetterReentryStopsBeforeTheNextBorrowOrReception(string at, int versions, int counts)
    {
        var fixture = new Fixture(); var binder = fixture.Create(); Exception? reentry = null;
        void Reenter() => reentry = Assert.Throws<InvalidOperationException>(() =>
            binder.BindOriginalExistingContributions(fixture.Census, fixture.Roster, fixture.Sink));
        if (at == "owner") fixture.Roster.OnSecondOwnerRead = Reenter;
        if (at == "version") fixture.Roster.OnSecondVersionRead = Reenter;
        if (at == "count") fixture.Roster.OnSecondCountRead = Reenter;
        Assert.Same(Assert.Throws<InvalidOperationException>(() => binder.BindOriginalExistingContributions(fixture.Census, fixture.Roster, fixture.Sink)), reentry);
        Assert.Same(reentry, binder.FirstFailure); Assert.True(binder.ContributionConstructionReturned);
        Assert.Same(fixture.Roster.Owner, binder.OriginalBaselineOwner); Assert.Equal((ulong)9, binder.OriginalBindingVersion);
        Assert.Equal(7, binder.OriginalStorageMemberCount); Assert.Equal(versions, fixture.Roster.VersionReads);
        Assert.Equal(counts, fixture.Roster.CountReads); Assert.False(binder.ContributionReceptionEntered);
        Assert.Empty(fixture.Sink.Order);
    }

    private sealed class Fixture
    {
        internal readonly object MetadataOwner = new(), ProviderOwner = new();
        internal readonly Roster Roster = new(); internal readonly Census Census = new();
        internal readonly Sink Sink = new(); internal readonly Scope Scope = new();
        internal InitialProfileBaselineMetadataBinder Create(OriginalBaselineCopiedMemberFactsLimits? selected = null)
            => new(MetadataOwner, ProviderOwner, Scope, "com.innvt.aquavelle.cloud-session",
                new(7, 0, 16384, 1024), 1000, 7, 4, selected ?? new(1, 16));
    }
    private sealed class Roster : IOriginalBaselineDiscoveredStorageRoster
    {
        internal readonly object Owner = new(); internal int OwnerReads, VersionReads, CountReads;
        internal bool ReplaceOwnerOnSecondRead; internal Exception? VersionFailure;
        internal Action? OnSecondOwnerRead, OnSecondVersionRead, OnSecondCountRead;
        public object OriginalOwnerFrame
        { get { if (++OwnerReads == 2) OnSecondOwnerRead?.Invoke(); return OwnerReads > 1 && ReplaceOwnerOnSecondRead ? new object() : Owner; } }
        public ulong OriginalBindingVersion
        { get { if (++VersionReads == 2) OnSecondVersionRead?.Invoke(); return VersionFailure is { } error ? throw error : 9UL; } }
        public int StorageMemberCount
        { get { if (++CountReads == 2) OnSecondCountRead?.Invoke(); return 7; } }
        public OriginalBaselineDiscoveredStorageMember ReadStorageMember(int index) => throw new NotSupportedException();
    }
    private sealed class Census : IOriginalBaselineReferenceCensus
    {
        public object OriginalOwnerFrame { get; } = new(); internal int Calls;
        public IReadOnlyList<OriginalBaselineReference> ReceivedDistinctReferences => throw new NotSupportedException();
        public void CheckOriginalContinuingCensus() { Calls++; throw new NotSupportedException(); }
        public void ReturnOriginalCensusReadUseOnce() { Calls++; throw new NotSupportedException(); }
    }
    private sealed class Scope : IOriginalBaselineConsistencyScope
    {
        public object OriginalOwnerFrame { get; } = new(); internal int Calls;
        public void InvokeOriginalConsistentCapture(Action sameSynchronousCapture) { Calls++; throw new NotSupportedException(); }
        public void InvokeOriginalBeforeMigrationCheck(Action sameSynchronousVerification) { Calls++; throw new NotSupportedException(); }
        public void CheckOriginalContinuingScope() { Calls++; throw new NotSupportedException(); }
        public void ReturnOriginalBaselineReadUseOnce() { Calls++; throw new NotSupportedException(); }
    }
    private sealed class Sink : IOriginalBaselineContributionPlanSink
    {
        internal readonly List<object> Order = []; internal Action? OnReceive; internal Exception? Failure;
        public void ReceiveOriginalContribution(IOriginalBaselineContribution actualContribution)
        { Order.Add(actualContribution); OnReceive?.Invoke(); if (Failure is { } error) throw error; }
    }
}
