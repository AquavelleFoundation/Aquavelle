// SPDX-License-Identifier: MPL-2.0
using System.Globalization;
using Aquavelle.Platform.Contracts;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

#pragma warning disable MVVMTK0034 // Explicit original-context publications commit guarded backing fields.
namespace Aquavelle.UI.Features.Connected;

/// <summary>Explicit model forecast request; never GPS, hardware observations or an automatic AI tool.</summary>
public partial class WeatherViewModel(CloudSessionViewModel session) : ConnectedFeatureViewModel(session)
{
    public int[] DayChoices { get; } = [1, 2, 3, 4, 5, 6, 7];
    [ObservableProperty] private string _latitude = "";
    [ObservableProperty] private string _longitude = "";
    [ObservableProperty] private int _days = 3;
    [ObservableProperty] private bool _disclosureAccepted;
    [ObservableProperty] private WeatherAvailabilityDto? _availability;
    [ObservableProperty] private WeatherForecastDto? _forecast;
    [RelayCommand] private Task CheckAvailabilityAsync()
    {
        var read = CaptureRead(nameof(DisclosureAccepted), nameof(Availability));
        return StartRead(read, async (current, client, ct) =>
        {
            current.Value(nameof(DisclosureAccepted), _disclosureAccepted, false, () => _disclosureAccepted = false);
            WeatherAvailabilityDto availability;
            try
            {
                availability = await client.GetAsync<WeatherAvailabilityDto>("api/v1/app-services/weather/availability", ct);
            }
            catch
            {
                if (current.Current) current.Value(nameof(Availability), _availability, null, () => _availability = null);
                throw;
            }
            current.Value(nameof(Availability), _availability, availability, () => _availability = availability);
            current.Status(availability.Message);
        }, true);
    }
    // Kept on the original invocation, independently of whether its private UI still owns publication.
    // A normal POST return is not undone by cancellation, retirement or a later observer failure.
    internal sealed class ForecastRequestOperation(string latitude, string longitude, int days, bool disclosed, int[] dayChoices,
        WeatherAvailabilityDto? availability)
    {
        internal string Latitude { get; } = latitude;
        internal string Longitude { get; } = longitude;
        internal int Days { get; } = days;
        internal bool Disclosed { get; } = disclosed;
        internal IReadOnlyList<int> DayChoices { get; } = Array.AsReadOnly(dayChoices);
        internal bool ProviderAvailable { get; } = availability?.Available == true;
        internal WeatherRecipientDto? ReviewedRecipient { get; } = availability?.Recipient is { } recipient
            ? new(recipient.Origin, recipient.ServiceArrangement, recipient.ConfigurationSha256) : null;
        internal Task? OriginalRequestTask { get; set; }
        internal Task<WeatherForecastDto>? ActualPostTask { get; set; }
        internal WeatherForecastDto? ActualReturnedValue { get; set; }
        internal bool ResponseReturned { get; set; }
        internal Exception? RequestFailure { get; set; }
        internal bool PublicationRetired { get; set; }
        internal Exception? PresentationFailure { get; set; }
        internal bool PublicationFailed => PresentationFailure is not null;
    }
    internal ForecastRequestOperation? LastForecastRequest { get; private set; }
    [RelayCommand] private Task RequestForecastAsync()
    {
        var work = new ForecastRequestOperation(Latitude, Longitude, Days, DisclosureAccepted, DayChoices.ToArray(), Availability);
        var read = CaptureRead(nameof(Latitude), nameof(Longitude), nameof(Days), nameof(DisclosureAccepted), nameof(Availability));
        LastForecastRequest = work;
        var original = StartRead(read, async (current, client, ct) =>
        {
            if (!Session.IsExternalDependencyAllowed(ExternalDependencyCatalog.WeatherForecastId))
                throw new NotSupportedException(Aquavelle.UI.Localization.AppText.Get("ui.external.dependency.weather.disabled"));
            if (!work.Disclosed) throw new ArgumentException(Aquavelle.UI.Localization.AppText.Get("ui.accept.the.rounded.location.disclosure.before.requesting.a.forecast"));
            if (!work.ProviderAvailable || !WeatherRecipientDto.IsComplete(work.ReviewedRecipient))
                throw new ArgumentException(Aquavelle.UI.Localization.AppText.Get("ui.weather.recipient.refresh.required"));
            if (!double.TryParse(work.Latitude, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var latitude)
                || !double.TryParse(work.Longitude, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var longitude)
                || !double.IsFinite(latitude) || !double.IsFinite(longitude) || latitude is < -90 or > 90 || longitude is < -180 or > 180
                || !work.DayChoices.Contains(work.Days)) throw new ArgumentException(Aquavelle.UI.Localization.AppText.Get("ui.enter.decimal.latitude.90.to.90.longitude.180.to.180.and.one.to"));
            WeatherForecastDto forecast;
            try
            {
                work.ActualPostTask = client.SendAsync<WeatherForecastDto>(HttpMethod.Post, "api/v1/app-services/weather/forecast",
                    new WeatherQueryInput(Math.Round(latitude, 3), Math.Round(longitude, 3), work.Days, true, work.ReviewedRecipient), ct);
                forecast = await work.ActualPostTask;
                work.ActualReturnedValue = forecast; work.ResponseReturned = true;
            }
            catch (Exception error) { work.RequestFailure = error; throw; }
            if (!current.Current) { work.PublicationRetired = true; return; }
            try
            {
                current.Value(nameof(Forecast), _forecast, forecast, () => _forecast = forecast);
                current.Status(Aquavelle.UI.Localization.AppText.Get("ui.model.derived.forecast.loaded.these.values.are.not.measurements.from.your.farm.or"));
            }
            catch (Exception error)
            {
                // A real callback failure and real retirement are separate facts. Neither
                // diagnostic manufactures currentness or changes the original POST outcome.
                if (ReadPublication.IsPresentationFailure(error)) work.PresentationFailure = ReadPublication.UnwrapPresentationFailure(error);
                work.PublicationRetired = !current.Current;
                throw;
            }
        }, true, presentationFailureStatus: () => work.ResponseReturned
            ? Aquavelle.UI.Localization.AppText.Get("ui.operation.response.received.presentation.failed") : null);
        work.OriginalRequestTask = original;
        return original;
    }
    public override void ClearPrivateContext()
    {
        var clear = BeginReadRetirement();
        clear.Value(nameof(Latitude), _latitude, "", () => _latitude = "");
        clear.Value(nameof(Longitude), _longitude, "", () => _longitude = "");
        clear.Value(nameof(Days), _days, 3, () => _days = 3);
        clear.Value(nameof(DisclosureAccepted), _disclosureAccepted, false, () => _disclosureAccepted = false);
        clear.Value(nameof(Availability), _availability, (WeatherAvailabilityDto?)null, () => _availability = null);
        clear.Value(nameof(Forecast), _forecast, (WeatherForecastDto?)null, () => _forecast = null);
        clear.ThrowIfFailed();
    }
}

#pragma warning restore MVVMTK0034
