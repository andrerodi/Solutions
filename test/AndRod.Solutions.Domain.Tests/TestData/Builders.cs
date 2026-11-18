using AndRod.Solutions.Base.Domain.ValueObjects;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Domain.DataTargets.RabbitMq;

namespace AndRod.Solutions.Domain.Tests.TestData;

internal static class Builders
{
    public const string VALID_OPC_UA_PATH = "ns=2;s=Line1.Temperature";

    public static OpcUaDataSourceConfiguration OpcUaConfiguration(
        string url = "opc.tcp://plc-01.local:4840"
    ) =>
        OpcUaDataSourceConfiguration.Create(
            new Uri(url, UriKind.RelativeOrAbsolute),
            "Basic256Sha256",
            "operator",
            Secret.Create("s3cret").Value
        );

    public static OpcUaDataSource OpcUaSource(string name = "Line 1") =>
        OpcUaDataSource.Create(name, OpcUaConfiguration());

    public const string RABBIT_MQ_URL = "amqp://broker.local:5672/plant";

    public static RabbitMqDataTargetConfiguration RabbitMqConfiguration(
        string url = RABBIT_MQ_URL,
        string exchange = "telemetry",
        string routingKey = "line1.temperature"
    ) =>
        RabbitMqDataTargetConfiguration.Create(
            new Uri(url, UriKind.RelativeOrAbsolute),
            exchange,
            routingKey
        );

    public static RabbitMqDataTarget RabbitMqTarget(string name = "Plant Broker") =>
        RabbitMqDataTarget.Create(name, RabbitMqConfiguration());
}
