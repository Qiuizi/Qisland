using System.Globalization;

namespace Qisland.Core;

public static class WeatherPresentation
{
    public static bool ShowsRain(int percent) => percent >= 30;

    public static (bool IsSunrise, DateTime At, bool Estimated)? NextSunEvent(
        DateTime now, DateTime forecastDate, string sunrise, string sunset, IReadOnlyList<DayWx> days)
    {
        (bool IsSunrise, DateTime At, bool Estimated)? next = null;
        void Consider(DateTime date, string time, bool isSunrise, bool estimated = false)
        {
            if (!TimeOnly.TryParseExact(time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var clock)) return;
            var at = date.Date + clock.ToTimeSpan();
            if (at > now && (next == null || at < next.Value.At)) next = (isSunrise, at, estimated);
        }

        Consider(forecastDate, sunrise, true);
        Consider(forecastDate, sunset, false);
        var hasLaterForecast = false;
        foreach (var day in days)
        {
            if (day.Date.Date <= forecastDate.Date) continue;
            hasLaterForecast = true;
            Consider(day.Date, day.Sunrise, true);
            Consider(day.Date, day.Sunset, false);
        }

        // 只有当天的日出日落时，次日沿用最接近的一组时间，供界面标注为估算。
        if (next == null && !hasLaterForecast && forecastDate.Date < DateTime.MaxValue.Date)
        {
            var tomorrow = forecastDate.Date.AddDays(1);
            Consider(tomorrow, sunrise, true, estimated: true);
            Consider(tomorrow, sunset, false, estimated: true);
        }
        return next;
    }

    public static (double Start, double End) TemperatureRange(double min, double max, double low, double high)
    {
        var span = max - min;
        if (span <= 0 || !double.IsFinite(span)) return (0.5, 0.5);
        var start = double.IsNaN(low) ? 0 : Math.Clamp((low - min) / span, 0, 1);
        var end = double.IsNaN(high) ? start : Math.Clamp((high - min) / span, start, 1);
        return (start, end);
    }
}
