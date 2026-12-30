// SPDX-License-Identifier: MPL-2.0
using System.Buffers.Binary;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using Innvt.Framework.Avalonia.Presentation;

namespace Aquavelle.UI.Features.Content;

public partial class MediaPreviewViewModel : ObservableObject, IDisposable
{
    private bool _disposed;
    private object _revision = new();
    private Bitmap? _image;
    // The preview owns decoded images; consumers borrow this display value.
    public Bitmap? Image => _image;
    public async Task ShowAsync(Uri uri, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var revision = _revision = new object();
        if (uri.Scheme != "https" || uri.UserInfo.Length != 0) throw new ArgumentException(Aquavelle.UI.Localization.AppText.Get("ui.images.need.an.approved.https.rendition"));
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(30) };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var operation = deadline.Token;
        using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, operation);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > 10 * 1024 * 1024) throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.this.image.exceeds.the.preview.size.limit"));
        await using var source = await response.Content.ReadAsStreamAsync(operation); using var buffer = new MemoryStream();
        var block = new byte[8192]; int count;
        while ((count = await source.ReadAsync(block, operation)) != 0)
        { if (buffer.Length + count > 10 * 1024 * 1024) throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.this.image.exceeds.the.preview.size.limit")); await buffer.WriteAsync(block.AsMemory(0, count), operation); }
        operation.ThrowIfCancellationRequested();
        var plan = ReadPreviewDecodePlan(buffer.GetBuffer(), checked((int)buffer.Length));
        buffer.Position = 0;
        var bitmap = await Task.Run(() => plan.UseWidth
            ? Bitmap.DecodeToWidth(buffer, plan.Edge)
            : Bitmap.DecodeToHeight(buffer, plan.Edge), operation);
        PublishBitmap(bitmap, revision, operation);
    }
    private void PublishBitmap(Bitmap bitmap, object revision, CancellationToken operation)
    {
        var cleanup = new PresentationCleanup();
        Bitmap? previous = null;
        var adopted = false;
        bool Current() => !_disposed && ReferenceEquals(revision, _revision) && !operation.IsCancellationRequested;
        cleanup.Attempt(() =>
        {
            if (Current())
            {
                OnPropertyChanging(nameof(Image));
                if (Current())
                {
                    previous = _image;
                    _image = bitmap;
                    adopted = true; // an actual transfer, even if Changed clears it again
                    OnPropertyChanged(nameof(Image));
                }
            }
            if (!adopted) operation.ThrowIfCancellationRequested();
        });
        // Dispose only this invocation's captured ownership. Reentrant callbacks
        // may have already retired an adopted bitmap or installed a newer one.
        if (adopted)
        {
            if (previous is not null) cleanup.Attempt(previous.Dispose);
        }
        else cleanup.Attempt(bitmap.Dispose);
        cleanup.ThrowIfFailed();
    }
    private static (bool UseWidth, int Edge) ReadPreviewDecodePlan(byte[] png, int length)
    {
        // The processed image rendition is a PNG with each original edge at most 2048.
        // Validate its fixed IHDR before handing any dimensions to the native decoder.
        ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10];
        if (length < 33 || length > png.Length || length > 10 * 1024 * 1024
            || !png.AsSpan(0, 8).SequenceEqual(signature)
            || BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(8, 4)) != 13
            || !png.AsSpan(12, 4).SequenceEqual("IHDR"u8))
            throw InvalidProcessedImage();

        var width = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16, 4));
        var height = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20, 4));
        if (width is 0 or > 2048 || height is 0 or > 2048)
            throw new InvalidDataException(Aquavelle.UI.Localization.AppText.Get("ui.this.image.exceeds.the.preview.size.limit"));
        var legalDepth = png[25] switch
        {
            0 => png[24] is 1 or 2 or 4 or 8 or 16,
            2 or 4 or 6 => png[24] is 8 or 16,
            3 => png[24] is 1 or 2 or 4 or 8,
            _ => false
        };
        if (!legalDepth || png[26] != 0 || png[27] != 0 || png[28] > 1)
            throw InvalidProcessedImage();
        uint crc = uint.MaxValue;
        for (var index = 12; index < 29; index++)
        {
            crc ^= png[index];
            for (var bit = 0; bit < 8; bit++)
                crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xedb88320u);
        }
        if (~crc != BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(29, 4)))
            throw InvalidProcessedImage();

        var shorter = Math.Min(width, height);
        var longer = Math.Max(width, height);
        // Anchor the shorter edge so aspect-ratio rounding cannot produce a zero edge.
        // Extremely thin images retain their bounded original size instead of upscaling.
        var edge = Math.Max(1u, shorter * Math.Min(1024u, longer) / longer);
        return (width <= height, checked((int)edge));
    }
    private static InvalidDataException InvalidProcessedImage() => new(
        Aquavelle.UI.Localization.AppText.Get("ui.the.image.has.no.ready.rendition"));
    public void Clear()
    {
        _revision = new();
        var previous = _image;
        _image = null; // close private display state before borrowed callbacks
        if (previous is null) return;
        var cleanup = new PresentationCleanup();
        cleanup.Attempt(() => OnPropertyChanging(nameof(Image)));
        // A nested empty Clear must not suppress this required null notice.
        // A newer non-null publication supplies its own Changed notification.
        if (_image is null) cleanup.Attempt(() => OnPropertyChanged(nameof(Image)));
        cleanup.Attempt(previous.Dispose);
        cleanup.ThrowIfFailed();
    }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Clear();
    }
}
