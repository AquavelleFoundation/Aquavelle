// SPDX-License-Identifier: MPL-2.0
using System.Collections.Specialized;
using System.Text;
using Aquavelle.Platform.Client;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Localization;
using CommunityToolkit.Mvvm.Input;
using Innvt.Framework.Core.Lifetime;

namespace Aquavelle.UI.Features.Discovery;

public partial class DiscoveryViewModel
{
    // Presentation data only; no enquiry-time revision exists in either received enquiry DTO.
    public sealed record EnquiryOriginDisplay(Guid ResourceId, Guid OwnerProfileId, string Name, string Description, long CurrentRevision, string Language);
    private sealed record EnquiryOriginValue(EnquiryOriginDisplay? Current = null);
    private readonly SourceSerializedObservablePublication<EnquiryOriginValue> _enquiryOriginValues;
    private INotifyCollectionChanged? _enquiryOriginRows;
    private NotifyCollectionChangedEventHandler? _enquiryOriginRowsHandler;
    internal Exception? EnquiryOriginFailure { get; private set; }
    internal PlatformApiException? EnquiryOriginApiFailure { get; private set; }
    public EnquiryOriginDisplay? CurrentEnquiryOrigin => _enquiryOriginValues.Read().Value.Current;
    public bool HasEnquiryOrigin => CurrentEnquiryOrigin is not null;

    partial void OnEnquiryChanging(EnquiryDto? value) => RetireEnquiryOrigin();
    partial void OnPlaceEnquiryChanging(PlaceEnquiryDto? value) => RetireEnquiryOrigin();
    protected override void RetirePrivatePresentation() => RetireEnquiryOrigin(notify: false);
    private void NotifyEnquiryOrigin(SourceSerializedObservablePublication<EnquiryOriginValue>.Snapshot? identity)
    {
        if (identity is null) return;
        foreach (var name in new[] { nameof(CurrentEnquiryOrigin), nameof(HasEnquiryOrigin) })
        {
            if (!_enquiryOriginValues.IsCurrentValue(this, identity)) return;
            OnPropertyChanged(name);
        }
    }
    private void RetireEnquiryOrigin(bool notify = true)
    {
        if (_enquiryOriginValues is null) return; // Base construction precedes the derived safe cell.
        SourceSerializedObservablePublication<EnquiryOriginValue>.Snapshot? identity;
        try
        {
            if (!_enquiryOriginValues.TryRetire(this, out identity))
                throw new InvalidOperationException("Original enquiry-origin retirement was refused.");
        }
        catch (Exception error) { EnquiryOriginFailure ??= error; throw; }
        finally
        {
            if (_enquiryOriginRows is { } rows && _enquiryOriginRowsHandler is { } handler) rows.CollectionChanged -= handler;
            _enquiryOriginRows = null; _enquiryOriginRowsHandler = null;
        }
        if (notify) NotifyEnquiryOrigin(identity);
    }
    [RelayCommand] private void CloseEnquiryOrigin()
    { if (!IsDisposed) RetireEnquiryOrigin(); }

    // A successful GET already contains Server-normalized values; reject malformed data, do not rewrite it.
    private static bool ReturnedOriginText(string? value, int graphemes, int bytes) => !string.IsNullOrWhiteSpace(value)
        && UnicodeLimits.Fits(value, graphemes, bytes) && !value.Contains('\0')
        && value == value.Trim().Normalize(NormalizationForm.FormC);
    private static bool ReturnedOriginLanguage(string? value) => ReturnedOriginText(value, 255, 512)
        && LocaleRules.IsWellFormedLanguageTag(value) && LocaleRules.NormalizeLanguageTag(value!) == value;

    [RelayCommand] private Task OpenEnquiryOriginAsync()
    {
        if (IsDisposed || IsBusy) return Task.CompletedTask;
        var enquiry = Enquiry; var placeEnquiry = PlaceEnquiry;
        var enquiries = Enquiries; var placeEnquiries = PlaceEnquiries;
        var account = Session.Account; var profile = Session.CurrentProfile;
        var read = CaptureRead(IsMarket ? nameof(Enquiry) : nameof(PlaceEnquiry));
        bool ExactSelectedRow() => IsMarket
            ? enquiry is not null && ReferenceEquals(Enquiry, enquiry) && ReferenceEquals(Enquiries, enquiries)
                && enquiries.Any(row => ReferenceEquals(row, enquiry))
            : placeEnquiry is not null && ReferenceEquals(PlaceEnquiry, placeEnquiry) && ReferenceEquals(PlaceEnquiries, placeEnquiries)
                && placeEnquiries.Any(row => ReferenceEquals(row, placeEnquiry));
        if (!ExactSelectedRow()) return Task.CompletedTask;
        RetireEnquiryOrigin(notify: false);
        var retired = _enquiryOriginValues.Read();
        object? stamp;
        try
        {
            if (!_enquiryOriginValues.TryBegin(this, out stamp) || stamp is null)
                throw new InvalidOperationException("Original enquiry-origin publication could not begin.");
        }
        catch (Exception error) { EnquiryOriginFailure ??= error; throw; }
        INotifyCollectionChanged rows = IsMarket ? enquiries : placeEnquiries;
        NotifyCollectionChangedEventHandler? rowsHandler = null;
        rowsHandler = (sender, args) =>
        {
            // An older multicast invocation cannot retire a newer source subscription.
            if (!ReferenceEquals(sender, rows) || !ReferenceEquals(_enquiryOriginRows, rows)
                || !ReferenceEquals(_enquiryOriginRowsHandler, rowsHandler)) return;
            if (args.Action == NotifyCollectionChangedAction.Reset || !ExactSelectedRow()) RetireEnquiryOrigin();
        };
        _enquiryOriginRows = rows; _enquiryOriginRowsHandler = rowsHandler;
        rows.CollectionChanged += rowsHandler;
        read.TargetCurrent = () => ExactSelectedRow() && ReferenceEquals(account, Session.Account)
            && ReferenceEquals(profile, Session.CurrentProfile) && _enquiryOriginValues.IsCurrent(this, stamp);
        var returned = false;
        return StartRead(read, async (current, client, ct) =>
        {
            current.Step(() => NotifyEnquiryOrigin(retired));
            var enquiryId = IsMarket ? enquiry!.Id : placeEnquiry!.Id;
            var resourceId = IsMarket ? enquiry!.ListingId : placeEnquiry!.PlaceId;
            var sender = IsMarket ? enquiry!.SenderProfileId : placeEnquiry!.SenderProfileId;
            var recipient = IsMarket ? enquiry!.RecipientProfileId : placeEnquiry!.RecipientProfileId;
            if (profile is null || enquiryId == Guid.Empty || resourceId == Guid.Empty || sender == Guid.Empty || recipient == Guid.Empty
                || profile.Id != sender && profile.Id != recipient)
                throw new InvalidDataException(AppText.Get("ui.enquiry.origin.unavailable"));
            if (IsMarket) ValidateEnquiryDelivery(enquiry!);
            EnquiryOriginDisplay display;
            if (IsMarket)
            {
                ListingDto listing;
                try { listing = await client.GetAsync<ListingDto>($"api/v1/app-services/listings/{resourceId:D}", ct); }
                catch (PlatformApiException error)
                {
                    EnquiryOriginApiFailure = error; EnquiryOriginFailure ??= error;
                    current.Status(AppText.Get("ui.enquiry.origin.unavailable")); return;
                }
                returned = true; ct.ThrowIfCancellationRequested(); current.Check();
                if (!ReturnedOriginText(listing.Title, 200, 800) || !ReturnedOriginText(listing.Description, 10000, 40000)
                    || !ReturnedOriginLanguage(listing.Language) || listing.Id != resourceId || listing.Revision <= 0 || listing.OwnerProfileId == Guid.Empty
                    || listing.OwnerProfileId != sender && listing.OwnerProfileId != recipient
                    || listing.OwnerProfileId != profile.Id && (listing.Status != "published" || listing.Eligibility != "approved"))
                    throw new InvalidDataException(AppText.Get("ui.enquiry.origin.unavailable"));
                display = new(listing.Id, listing.OwnerProfileId, listing.Title, listing.Description, listing.Revision, listing.Language);
            }
            else
            {
                PlaceDto place;
                try { place = await client.GetAsync<PlaceDto>($"api/v1/app-services/places/{resourceId:D}", ct); }
                catch (PlatformApiException error)
                {
                    EnquiryOriginApiFailure = error; EnquiryOriginFailure ??= error;
                    current.Status(AppText.Get("ui.enquiry.origin.unavailable")); return;
                }
                returned = true; ct.ThrowIfCancellationRequested(); current.Check();
                if (!ReturnedOriginText(place.Name, 200, 800) || !ReturnedOriginText(place.Description, 10000, 40000)
                    || !ReturnedOriginLanguage(place.Language) || place.Id != resourceId || place.Revision <= 0 || place.HostProfileId == Guid.Empty
                    || place.HostProfileId != sender && place.HostProfileId != recipient
                    || place.HostProfileId != profile.Id && (place.Status != "published" || place.CurationStatus != "approved" || !place.NoZooOrCaptiveEntertainment))
                    throw new InvalidDataException(AppText.Get("ui.enquiry.origin.unavailable"));
                display = new(place.Id, place.HostProfileId, place.Name, place.Description, place.Revision, place.Language);
            }
            current.Step(() => _enquiryOriginValues.TryPublish(this, stamp, entry => entry with { Current = display },
                [nameof(CurrentEnquiryOrigin), nameof(HasEnquiryOrigin)], () => current.Current,
                (a, b) => ReferenceEquals(a.Current, b.Current), OnPropertyChanging, OnPropertyChanged));
            current.Status(AppText.Get("ui.enquiry.origin.loaded"));
        }, true, presentationFailureStatus: () => returned ? AppText.Get("ui.operation.response.received.presentation.failed") : null);
    }
}
