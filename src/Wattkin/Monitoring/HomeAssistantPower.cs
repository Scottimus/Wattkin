using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MQTTnet;
using MQTTnet.Protocol;

namespace Wattkin.Monitoring;

/// <summary>Opt-in publication of live power readings to an MQTT broker.</summary>
internal sealed class HomeAssistantPower
{
    private const int ExpireSeconds = 35;
    private static readonly TimeSpan PublishInterval = TimeSpan.FromSeconds(10);
    private readonly CancellationTokenSource _stop = new();

    private sealed record Configuration(string Host, int Port, string Username,
        string EncryptedPassword, string DeviceId, bool UseTls);

    internal static HomeAssistantPower? Start(Func<Snapshot?> latest)
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Wattkin", "home-assistant.json");
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var configuration = JsonSerializer.Deserialize<Configuration>(File.ReadAllText(path));
            if (configuration is null || Uri.CheckHostName(configuration.Host) == UriHostNameType.Unknown
                || configuration.Port is < 1 or > 65535 || string.IsNullOrWhiteSpace(configuration.Username)
                || string.IsNullOrWhiteSpace(configuration.EncryptedPassword)
                || !Guid.TryParseExact(configuration.DeviceId, "N", out var id))
            {
                Log.Warn("Home Assistant MQTT settings are incomplete. Run the configuration script again.");
                return null;
            }

            var passwordBytes = ProtectedData.Unprotect(Convert.FromBase64String(configuration.EncryptedPassword),
                null, DataProtectionScope.CurrentUser);
            try
            {
                var builder = new MqttClientOptionsBuilder()
                    .WithClientId($"wattkin_{id:N}")
                    .WithTcpServer(configuration.Host, configuration.Port)
                    .WithCredentials(configuration.Username, Encoding.UTF8.GetString(passwordBytes));
                if (configuration.UseTls)
                {
                    builder.WithTlsOptions(options => options.UseTls());
                }
                return new HomeAssistantPower(builder.Build(), $"wattkin_{id:N}", latest);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(passwordBytes);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
            or CryptographicException or FormatException or ArgumentException)
        {
            Log.Warn("Home Assistant MQTT settings could not be loaded for this Windows user.");
            return null;
        }
    }

    private HomeAssistantPower(MqttClientOptions options, string id, Func<Snapshot?> latest)
    {
        _ = Task.Run(() => PublishAsync(options, id, latest, _stop.Token));
    }

    internal void Stop() => _stop.Cancel();

    private static async Task PublishAsync(MqttClientOptions options, string id, Func<Snapshot?> latest,
        CancellationToken stop)
    {
        using var client = new MqttClientFactory().CreateMqttClient();
        using var timer = new PeriodicTimer(PublishInterval);
        var configured = false;
        var failureLogged = false;
        try
        {
            do
            {
                using var request = CancellationTokenSource.CreateLinkedTokenSource(stop);
                request.CancelAfter(TimeSpan.FromSeconds(5));
                try
                {
                    if (!client.IsConnected)
                    {
                        configured = false;
                        var result = await client.ConnectAsync(options, request.Token);
                        if (result.ResultCode != MqttClientConnectResultCode.Success)
                        {
                            throw new InvalidOperationException("The broker rejected the MQTT connection.");
                        }
                    }

                    if (!configured)
                    {
                        await RegisterSensorAsync(client, id, "laptop_w", "Laptop power", request.Token);
                        await RegisterSensorAsync(client, id, "cpu_w", "CPU package power", request.Token);
                        configured = true;
                        Log.Info("Home Assistant MQTT sensors registered.");
                    }

                    if (latest() is { } snapshot && DateTime.UtcNow - snapshot.TimestampUtc <= 2 * PublishInterval)
                    {
                        var power = snapshot.Power;
                        var message = new MqttApplicationMessageBuilder().WithTopic(StateTopic(id))
                            .WithPayload(Sample(power.Source, power.SystemWatts, power.CpuPackageWatts)).Build();
                        await client.PublishAsync(message, request.Token);
                    }
                    failureLogged = false;
                }
                catch (Exception) when (!stop.IsCancellationRequested)
                {
                    if (!failureLogged)
                    {
                        Log.Warn("Home Assistant MQTT publishing failed. Check broker connectivity and credentials. Wattkin will retry.");
                        failureLogged = true;
                    }
                }
            } while (await timer.WaitForNextTickAsync(stop));
        }
        catch (Exception) when (stop.IsCancellationRequested)
        {
            // Stopping the app cancels pending network work. Home Assistant expires the last reading.
        }
    }

    private static async Task RegisterSensorAsync(IMqttClient client, string id, string key, string name,
        CancellationToken cancellationToken)
    {
        var message = new MqttApplicationMessageBuilder().WithTopic($"homeassistant/sensor/{id}/{key}/config")
            .WithPayload(Discovery(id, key, name)).WithRetainFlag()
            .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce).Build();
        var result = await client.PublishAsync(message, cancellationToken);
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException("The broker rejected MQTT sensor discovery.");
        }
    }

    private static string StateTopic(string id) => $"wattkin/{id}/power";

    internal static string Discovery(string id, string key, string name) => JsonSerializer.Serialize(new
    {
        name,
        unique_id = $"{id}_{key}",
        state_topic = StateTopic(id),
        value_template = "{{ value_json." + key + " }}",
        json_attributes_topic = StateTopic(id),
        json_attributes_template = "{{ {'source': value_json.source} | tojson }}",
        device_class = "power",
        state_class = "measurement",
        unit_of_measurement = "W",
        expire_after = ExpireSeconds,
        device = new { identifiers = new[] { id }, name = "Wattkin laptop" },
    });

    internal static string Sample(PowerSource source, double? watts, double? cpuWatts) => JsonSerializer.Serialize(new
    {
        laptop_w = source is PowerSource.BatteryMeasured or PowerSource.AcEstimated ? ValidWatts(watts) : null,
        cpu_w = ValidWatts(cpuWatts),
        source = source switch
        {
            PowerSource.BatteryMeasured => "battery_measured",
            PowerSource.AcEstimated => "ac_estimated",
            PowerSource.AcCpuOnly => "ac_cpu_only",
            _ => "unknown",
        },
    });

    private static double? ValidWatts(double? value) => value is >= 0 and < double.PositiveInfinity ? value : null;
}
