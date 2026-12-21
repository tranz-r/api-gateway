using APIGateway.Proxy.Configuration;
using Microsoft.Extensions.Configuration;
using Serilog;
using Serilog.Sinks.OpenTelemetry;
using Xunit;

namespace APIGateway.Proxy.UnitTests.Configuration;

public sealed class ObservabilityConfigurationTests
{
    [Fact]
    public void IsOtlpExportEnabled_ReturnsFalse_WhenEndpointIsMissing()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["OTEL_EXPORTER_OTLP_ENDPOINT"] = "",
                ["OTEL_EXPORTER_OTLP_LOGS_ENDPOINT"] = ""
            })
            .Build();

        Assert.False(ApiGatewayConfiguration.IsOtlpExportEnabled(configuration));
    }

    [Fact]
    public void IsOtlpExportEnabled_ReturnsFalse_WhenSdkDisabledIsTrue()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["OTEL_SDK_DISABLED"] = "true",
                ["OTEL_EXPORTER_OTLP_ENDPOINT"] = "http://collector:4317"
            })
            .Build();

        Assert.False(ApiGatewayConfiguration.IsOtlpExportEnabled(configuration));
    }

    [Fact]
    public void IsOtlpExportEnabled_ReturnsTrue_WhenEndpointConfigured()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["OTEL_EXPORTER_OTLP_ENDPOINT"] = "http://collector:4317"
            })
            .Build();

        Assert.True(ApiGatewayConfiguration.IsOtlpExportEnabled(configuration));
    }

    [Fact]
    public void ResolveOtlpProtocol_RespectsHttpProtobuf_AndDefaultsToGrpc()
    {
        var httpConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["OTEL_EXPORTER_OTLP_PROTOCOL"] = "http/protobuf"
            })
            .Build();

        var defaultConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>())
            .Build();

        Assert.Equal(OtlpProtocol.HttpProtobuf, ApiGatewayConfiguration.ResolveOtlpProtocol(httpConfig));
        Assert.Equal(OtlpProtocol.Grpc, ApiGatewayConfiguration.ResolveOtlpProtocol(defaultConfig));
    }

    [Fact]
    public void ParseResourceAttributes_IncludesDeploymentEnvironmentAndServiceName()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["OTEL_RESOURCE_ATTRIBUTES"] = "deployment.environment=staging,service.name=override"
            })
            .Build();

        var attrs = ApiGatewayConfiguration.ParseResourceAttributes(
            configuration,
            ApiGatewayConfiguration.ServiceName);

        Assert.Equal("staging", attrs["deployment.environment"]);
        Assert.Equal(ApiGatewayConfiguration.ServiceName, attrs["service.name"]);
    }

    [Fact]
    public void ConfigureGatewaySerilog_CreatesLogger_WithAndWithoutOtlpEndpoint()
    {
        var disabledConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["OTEL_SDK_DISABLED"] = "true"
            })
            .Build();

        using var disabledLogger = new LoggerConfiguration()
            .ConfigureGatewaySerilog(disabledConfig)
            .CreateLogger();

        Assert.NotNull(disabledLogger);

        var enabledConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["OTEL_EXPORTER_OTLP_ENDPOINT"] = "http://127.0.0.1:4317",
                ["OTEL_RESOURCE_ATTRIBUTES"] = "deployment.environment=staging"
            })
            .Build();

        using var enabledLogger = new LoggerConfiguration()
            .ConfigureGatewaySerilog(enabledConfig)
            .CreateLogger();

        Assert.NotNull(enabledLogger);
    }
}
