// SPDX-License-Identifier: MPL-2.0
using System.Windows.Input;
using Avalonia.Controls;
namespace Aquavelle.UI.Features.Connected;
public partial class WeatherView : UserControl
{
    public WeatherView() => InitializeComponent();
    internal (Button Target, Func<WeatherViewModel, ICommand?> ReadCommand,
        Func<WeatherViewModel, object?> ReadParameter)[] GetCommandTargetDeclarations() =>
    [
        (CheckAvailabilityAction, source => source.CheckAvailabilityCommand, _ => null),
        (RequestForecastAction, source => source.RequestForecastCommand, _ => null),
    ];
}
