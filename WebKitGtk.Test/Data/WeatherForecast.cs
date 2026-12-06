namespace WebKitGtk.Test.Data;

using System;

public class WeatherForecast
{
    public DateTime Date { get; set; }

    public int TemperatureC { get; set; }

    public int TemperatureF => (int)Math.Round(TemperatureC * 9.0 / 5 + 32);

    public string? Summary { get; set; }
}
