# OPC PLC models

`AndRodBoiler.NodeSet2.xml` adds a boiler with structured (complex-type) values to
[OPC PLC](https://github.com/Azure-Samples/iot-edge-opc-plc):

```sh
docker run -p 50000:50000 -v ./tools/opcplc:/models mcr.microsoft.com/iotedge/opc-plc:latest \
  --pn=50000 --autoaccept --ns2=/models/AndRodBoiler.NodeSet2.xml
```

Below `Objects` → `AndRod Boiler`:

| Variable       | Data type                                                            |
|----------------|----------------------------------------------------------------------|
| `BoilerStatus` | `BoilerDataType { Temperature { Top, Bottom }, Pressure, HeaterState }` |
| `Temperature`  | `BoilerTemperatureDataType { Top, Bottom }`                          |
| `HeaterState`  | `HeaterStateEnumeration` (Off = 0, On = 1)                           |
| `Pressure`     | `Double`                                                             |

The nodes live in OPC PLC's own namespace `http://microsoft.com/Opc/OpcPlc/` (`ns=3`), e.g.
`ns=3;s=AndRod.Boiler.BoilerStatus`, `ns=3;s=AndRod.Boiler.Temperature`, `ns=3;s=AndRod.Boiler.HeaterState`
and `ns=3;s=AndRod.Boiler.Pressure`. They have to: OPC PLC only serves nodes of its own namespaces, and nodes
of any other namespace report `BadNodeIdUnknown`.

The values are not simulated: they keep their initial value until a client writes to them.
