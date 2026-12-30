// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Aquavelle.UI.Features.Content;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Aquavelle.UI.Tests.Features.Content;

// These real-bitmap cases exercise the actual post-decode receiver. They do not
// substitute a decoder/transport or establish whole ShowAsync/native behavior.
public sealed class MediaPreviewPublicationTests
{
    [AvaloniaFact]
    public void CurrentPublicationKeepsPreviousAliveThroughChangingAndTransfersTheNewDisplay()
    {
        using var preview = new MediaPreviewViewModel();
        var first = NewImage();
        Publish(preview, first, BeginDecodedPublication(preview));
        Assert.Same(first, preview.Image);
        var next = NewImage();
        Bitmap? changingValue = null;
        PropertyChangingEventHandler changing = (_, args) =>
        { if (args.PropertyName == nameof(preview.Image)) changingValue = preview.Image; };
        preview.PropertyChanging += changing;
        try
        {
            Publish(preview, next, BeginDecodedPublication(preview));
            Assert.Same(first, changingValue);
            Assert.Same(next, preview.Image);
        }
        finally { preview.PropertyChanging -= changing; }
    }

    [AvaloniaFact]
    public void ClearOrDisposeDuringChangingPreventsTheOriginalDecodedImageFromBeingAdopted()
    {
        foreach (var dispose in new[] { false, true })
        {
            using var preview = new MediaPreviewViewModel();
            var original = BeginDecodedPublication(preview);
            PropertyChangingEventHandler changing = (_, args) =>
            {
                if (args.PropertyName != nameof(preview.Image)) return;
                if (dispose) preview.Dispose(); else preview.Clear();
            };
            preview.PropertyChanging += changing;
            try
            {
                Publish(preview, NewImage(), original);
                Assert.Null(preview.Image);
            }
            finally { preview.PropertyChanging -= changing; }
        }
    }

    [AvaloniaFact]
    public void ClearOrDisposeDuringChangedRetiresAnAlreadyTransferredImage()
    {
        foreach (var dispose in new[] { false, true })
        {
            using var preview = new MediaPreviewViewModel();
            PropertyChangedEventHandler changed = (_, args) =>
            {
                if (args.PropertyName != nameof(preview.Image) || preview.Image is null) return;
                if (dispose) preview.Dispose(); else preview.Clear();
            };
            preview.PropertyChanged += changed;
            try
            {
                Publish(preview, NewImage(), BeginDecodedPublication(preview));
                Assert.Null(preview.Image);
            }
            finally { preview.PropertyChanged -= changed; }
        }
    }

    [AvaloniaFact]
    public void ThrowingChangingPreservesThePreviousDisplayAndTheOriginalObserverFailure()
    {
        using var preview = new MediaPreviewViewModel();
        var first = NewImage();
        Publish(preview, first, BeginDecodedPublication(preview));
        var originalFailure = new InvalidOperationException("original Changing failure");
        PropertyChangingEventHandler changing = (_, args) =>
        { if (args.PropertyName == nameof(preview.Image)) throw originalFailure; };
        preview.PropertyChanging += changing;
        try
        {
            Assert.Same(originalFailure, Assert.Throws<InvalidOperationException>(() =>
                Publish(preview, NewImage(), BeginDecodedPublication(preview))));
            Assert.Same(first, preview.Image);
        }
        finally { preview.PropertyChanging -= changing; }
    }

    [AvaloniaFact]
    public void ThrowingChangedPreservesTheTransferredDisplayUntilItsOwnedClear()
    {
        using var preview = new MediaPreviewViewModel();
        Publish(preview, NewImage(), BeginDecodedPublication(preview));
        var next = NewImage();
        var originalFailure = new InvalidOperationException("original Changed failure");
        PropertyChangedEventHandler changed = (_, args) =>
        { if (args.PropertyName == nameof(preview.Image)) throw originalFailure; };
        preview.PropertyChanged += changed;
        try
        {
            Assert.Same(originalFailure, Assert.Throws<InvalidOperationException>(() =>
                Publish(preview, next, BeginDecodedPublication(preview))));
            Assert.Same(next, preview.Image);
        }
        finally { preview.PropertyChanged -= changed; }
        preview.Clear();
        Assert.Null(preview.Image);
    }

    [AvaloniaFact]
    public void MandatoryClearClosesTheDisplayBeforeBothFailingNotificationsAndRetainsTheirOrder()
    {
        using var preview = new MediaPreviewViewModel();
        Publish(preview, NewImage(), BeginDecodedPublication(preview));
        var first = new InvalidOperationException("Changing");
        var second = new ArgumentException("Changed");
        PropertyChangingEventHandler changing = (_, args) =>
        { if (args.PropertyName == nameof(preview.Image)) { Assert.Null(preview.Image); throw first; } };
        PropertyChangedEventHandler changed = (_, args) =>
        { if (args.PropertyName == nameof(preview.Image)) { Assert.Null(preview.Image); throw second; } };
        preview.PropertyChanging += changing;
        preview.PropertyChanged += changed;
        try
        {
            var failure = Assert.Throws<AggregateException>(preview.Clear);
            Assert.Equal(2, failure.InnerExceptions.Count);
            Assert.Same(first, failure.InnerExceptions[0]);
            Assert.Same(second, failure.InnerExceptions[1]);
            Assert.Null(preview.Image);
        }
        finally { preview.PropertyChanging -= changing; preview.PropertyChanged -= changed; }
    }

    [AvaloniaFact]
    public void NestedEmptyClearStillNotifiesTheOriginalRequiredNull()
    {
        using var preview = new MediaPreviewViewModel();
        Publish(preview, NewImage(), BeginDecodedPublication(preview));
        var nullNotices = 0;
        PropertyChangingEventHandler changing = (_, args) =>
        { if (args.PropertyName == nameof(preview.Image)) preview.Clear(); };
        PropertyChangedEventHandler changed = (_, args) =>
        { if (args.PropertyName == nameof(preview.Image) && preview.Image is null) nullNotices++; };
        preview.PropertyChanging += changing;
        preview.PropertyChanged += changed;
        try { preview.Clear(); Assert.Null(preview.Image); Assert.Equal(1, nullNotices); }
        finally { preview.PropertyChanging -= changing; preview.PropertyChanged -= changed; }
    }

    [AvaloniaFact]
    public void ANewerPostDecodePublicationDuringClearKeepsItsImageAndOwnNotification()
    {
        using var preview = new MediaPreviewViewModel();
        Publish(preview, NewImage(), BeginDecodedPublication(preview));
        var next = NewImage();
        var entered = false;
        var nullNotices = 0;
        PropertyChangingEventHandler changing = (_, args) =>
        {
            if (args.PropertyName != nameof(preview.Image) || entered) return;
            entered = true;
            Publish(preview, next, BeginDecodedPublication(preview));
        };
        PropertyChangedEventHandler changed = (_, args) =>
        { if (args.PropertyName == nameof(preview.Image) && preview.Image is null) nullNotices++; };
        preview.PropertyChanging += changing;
        preview.PropertyChanged += changed;
        try { preview.Clear(); Assert.Same(next, preview.Image); Assert.Equal(0, nullNotices); }
        finally { preview.PropertyChanging -= changing; preview.PropertyChanged -= changed; }
    }

    [AvaloniaFact]
    public void AStaleDecodedReceiptCannotReplaceTheNewerDisplay()
    {
        using var preview = new MediaPreviewViewModel();
        var oldRevision = BeginDecodedPublication(preview);
        var current = NewImage();
        Publish(preview, current, BeginDecodedPublication(preview));
        Publish(preview, NewImage(), oldRevision);
        Assert.Same(current, preview.Image);
    }

    [AvaloniaFact]
    public void CancellationBeforeTransferPreservesTheCurrentImageAndOriginalCancellation()
    {
        using var preview = new MediaPreviewViewModel();
        var current = NewImage();
        Publish(preview, current, BeginDecodedPublication(preview));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var failure = Assert.Throws<OperationCanceledException>(() =>
            Publish(preview, NewImage(), BeginDecodedPublication(preview), cancellation.Token));
        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Same(current, preview.Image);
    }

    [AvaloniaFact]
    public async Task DisposedPublicShowRefusesBeforeAnyTransportAndCannotReopenThePreview()
    {
        var preview = new MediaPreviewViewModel();
        Publish(preview, NewImage(), BeginDecodedPublication(preview));
        preview.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            preview.ShowAsync(new Uri("https://example.invalid/image.png"), CancellationToken.None));
        preview.Dispose();
        Assert.Null(preview.Image);
    }

    [AvaloniaFact]
    public async Task PublicInvalidUriRetiresTheEarlierDecodedReceiptBeforeTransport()
    {
        using var preview = new MediaPreviewViewModel();
        var oldRevision = BeginDecodedPublication(preview);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            preview.ShowAsync(new Uri("http://example.invalid/image.png"), CancellationToken.None));
        Publish(preview, NewImage(), oldRevision);
        Assert.Null(preview.Image);
    }

    private static Bitmap NewImage() => new WriteableBitmap(new PixelSize(1, 1), new Vector(96, 96),
        PixelFormat.Bgra8888, AlphaFormat.Premul);

    private static object BeginDecodedPublication(MediaPreviewViewModel preview)
    {
        // Reproduce the actual ShowAsync receipt identity at the post-decode seam.
        // No HTTP/decode invocation or success is implied by these boundary cases.
        var revision = new object();
        var field = typeof(MediaPreviewViewModel).GetField("_revision", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        field.SetValue(preview, revision);
        return revision;
    }

    private static void Publish(MediaPreviewViewModel preview, Bitmap image, object revision, CancellationToken token = default)
    {
        var method = typeof(MediaPreviewViewModel).GetMethod("PublishBitmap", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);
        try { method.Invoke(preview, [image, revision, token]); }
        catch (TargetInvocationException error) when (error.InnerException is { } original)
        { ExceptionDispatchInfo.Capture(original).Throw(); }
    }
}
