// SPDX-License-Identifier: MPL-2.0
using System.ComponentModel;
using System.Net;
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Aquavelle.UI.Features.Connected;
using Avalonia.Headless.XUnit;
namespace Aquavelle.UI.Tests.Features.Connected;

// Existing actual Session/Gateway/read-publication owners and original full Tasks. ALL UNRUN.
public sealed partial class CloudSessionTests
{
    private static WeatherAvailabilityDto ReviewedWeatherAvailability(string hash="a")=>new(true,"configured","Actual fixture recipient",new("https://weather.fixture.invalid","self-hosted",new(hash[0],64)));
    [AvaloniaFact]
    public async Task Weather_request_captures_complete_recipient_in_the_actual_body_and_retains_original_return_task()
    {
        var clock=new Clock();var http=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,http);using var owner=new WeatherViewModel(session);var received=ReviewedWeatherAvailability();
        http.Route=async(request,ct)=>{if(request.Method==HttpMethod.Get)return PresentationJson(received,PlatformJsonContext.Default.WeatherAvailabilityDto);using var raw=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));Assert.Equal("https://weather.fixture.invalid",raw.RootElement.GetProperty("reviewedRecipient").GetProperty("origin").GetString());Assert.Equal("self-hosted",raw.RootElement.GetProperty("reviewedRecipient").GetProperty("serviceArrangement").GetString());Assert.Equal(new string('a',64),raw.RootElement.GetProperty("reviewedRecipient").GetProperty("configurationSha256").GetString());return PresentationJson(PostForecast("returned recipient fixture"),PlatformJsonContext.Default.WeatherForecastDto);};
        await owner.CheckAvailabilityCommand.ExecuteAsync(null);owner.Latitude="12.34567";owner.Longitude="80.22";owner.DisclosureAccepted=true;var actual=owner.RequestForecastCommand.ExecuteAsync(null);await actual;var work=owner.LastForecastRequest!;Assert.Same(actual,work.OriginalRequestTask);Assert.NotNull(work.ActualPostTask);Assert.True(work.ResponseReturned);Assert.Equal(received.Recipient,owner.Availability!.Recipient);Assert.Equal(received.Recipient,work.ReviewedRecipient);Assert.NotSame(owner.Availability.Recipient,work.ReviewedRecipient);
    }
    [AvaloniaTheory][InlineData("missing")][InlineData("unavailable")][InlineData("malformed")]
    public async Task Weather_new_client_refuses_incomplete_or_unavailable_metadata_without_a_POST(string damage)
    {
        var clock=new Clock();var http=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,http);using var owner=new WeatherViewModel(session){Latitude="12",Longitude="80",Days=1,DisclosureAccepted=true};var received=ReviewedWeatherAvailability();
        owner.Availability=damage=="missing"?new(true,"configured","Legacy boolean only"):damage=="unavailable"?received with{Available=false}:received with{Recipient=received.Recipient! with{ConfigurationSha256="incomplete"}};var calls=0;http.Route=(_,_)=>{calls++;throw new InvalidOperationException("No POST for incomplete metadata");};await owner.RequestForecastCommand.ExecuteAsync(null);Assert.Equal(0,calls);Assert.Null(owner.LastForecastRequest!.ActualPostTask);Assert.False(owner.LastForecastRequest.ResponseReturned);Assert.Equal("12",owner.Latitude);
    }
    [AvaloniaTheory][InlineData(false)][InlineData(true)]
    public async Task Weather_forecast_original_response_cannot_publish_after_actual_availability_or_coordinate_ABA(bool coordinate)
    {
        var clock=new Clock();var http=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,http);using var owner=new WeatherViewModel(session){Latitude="12",Longitude="80",Days=1,Availability=ReviewedWeatherAvailability(),DisclosureAccepted=true};var received=owner.Availability;var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var returned=new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);http.Route=(_,_)=>{entered.TrySetResult();return returned.Task;};
        var actual=owner.RequestForecastCommand.ExecuteAsync(null);try{await entered.Task.WaitAsync(TimeSpan.FromSeconds(10),TestContext.Current.CancellationToken);if(coordinate){owner.Latitude="13";owner.Latitude="12";}else{owner.Availability=ReviewedWeatherAvailability("b");owner.Availability=received;}returned.TrySetResult(PresentationJson(PostForecast("old response"),PlatformJsonContext.Default.WeatherForecastDto));await actual;Assert.Null(owner.Forecast);Assert.True(owner.LastForecastRequest!.ResponseReturned);Assert.True(owner.LastForecastRequest.PublicationRetired);Assert.Null(owner.LastForecastRequest.RequestFailure);Assert.Same(actual,owner.LastForecastRequest.OriginalRequestTask);}
        finally{returned.TrySetResult(PresentationJson(PostForecast("old response"),PlatformJsonContext.Default.WeatherForecastDto));await actual;}
    }
    [AvaloniaTheory][InlineData(false)][InlineData(true)]
    public async Task Explicit_weather_refresh_clears_prior_consent_even_when_the_metadata_request_fails(bool fail)
    {
        var clock=new Clock();var http=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,http);using var owner=new WeatherViewModel(session){Latitude=" raw latitude ",Longitude=" raw longitude ",Availability=ReviewedWeatherAvailability(),DisclosureAccepted=true};var calls=0;
        http.Route=(request,_)=>{calls++;Assert.Equal(HttpMethod.Get,request.Method);return Task.FromResult(fail?new HttpResponseMessage(HttpStatusCode.ServiceUnavailable){Content=new StringContent("Unavailable")}:PresentationJson(ReviewedWeatherAvailability("b"),PlatformJsonContext.Default.WeatherAvailabilityDto));};
        await owner.CheckAvailabilityCommand.ExecuteAsync(null);Assert.False(owner.DisclosureAccepted);Assert.Equal(" raw latitude ",owner.Latitude);Assert.Equal(" raw longitude ",owner.Longitude);Assert.Equal(1,calls);if(fail)Assert.Null(owner.Availability);else Assert.Equal(ReviewedWeatherAvailability("b").Recipient,owner.Availability!.Recipient);Assert.Null(owner.LastForecastRequest);
    }
    [AvaloniaFact]
    public async Task Weather_refresh_clear_callback_cannot_erase_a_newer_raw_input_or_availability()
    {
        var clock=new Clock();var http=new Gateway();using var session=await CreateAsync(new Authorization(clock),clock,http);using var owner=new WeatherViewModel(session){Latitude="12",Longitude="80",Availability=ReviewedWeatherAvailability(),DisclosureAccepted=true};var newer=ReviewedWeatherAvailability("b");var fired=false;var calls=0;
        PropertyChangingEventHandler callback=(_,e)=>{if(!fired&&e.PropertyName==nameof(owner.DisclosureAccepted)){fired=true;owner.Latitude=" newer raw input ";owner.Availability=newer;}};owner.PropertyChanging+=callback;http.Route=(_,_)=>{calls++;throw new InvalidOperationException("Retired clear must not GET");};
        try{await owner.CheckAvailabilityCommand.ExecuteAsync(null);Assert.True(fired);Assert.Equal(" newer raw input ",owner.Latitude);Assert.Same(newer,owner.Availability);Assert.Equal(0,calls);Assert.Null(owner.LastForecastRequest);}
        finally{owner.PropertyChanging-=callback;}
    }

}
