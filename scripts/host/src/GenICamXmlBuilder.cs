using System.Text;
using System.Xml;
using System.Xml.Schema;

namespace VirtualCameraHost;

public static class GenICamXmlBuilder
{
    public const uint XmlBaseAddress = 0x10000000;

    public static string BuildXml(string xmlModelName = "VGC_AreaScan_Sim", string vendorName = "VirtualCam")
    {
        // GenApi 1.1 Schema 严格兼容 Cognex VisionPro 9.0 CR2 (GenApi v2.4)、MVS 和 HALCON GenICamTL
        var safeModel = SanitizeCName(xmlModelName, "VGC_AreaScan_Sim");
        var safeVendor = SanitizeAttr(vendorName, "VirtualCam");

        return $"""
            <?xml version="1.0" encoding="utf-8"?>
            <RegisterDescription
              ModelName="{safeModel}"
              VendorName="{safeVendor}"
              StandardNameSpace="None"
              SchemaMajorVersion="1"
              SchemaMinorVersion="1"
              SchemaSubMinorVersion="0"
              MajorVersion="1"
              MinorVersion="1"
              SubMinorVersion="0"
              ProductGuid="11111111-2222-3333-4444-555555555555"
              VersionGuid="66666666-7777-8888-9999-000000000003"
              xmlns="http://www.genicam.org/GenApi/Version_1_1"
              xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"
              xsi:schemaLocation="http://www.genicam.org/GenApi/Version_1_1 http://www.genicam.org/GenApi/GenApiSchema_Version_1_1.xsd">

              <Category Name="Root" NameSpace="Standard">
                <pFeature>DeviceControl</pFeature>
                <pFeature>ImageFormatControl</pFeature>
                <pFeature>AcquisitionControl</pFeature>
                <pFeature>AnalogControl</pFeature>
                <pFeature>TransportLayerControl</pFeature>
              </Category>

              <Category Name="DeviceControl" NameSpace="Standard">
                <pFeature>DeviceVendorName</pFeature>
                <pFeature>DeviceModelName</pFeature>
                <pFeature>DeviceVersion</pFeature>
                <pFeature>DeviceID</pFeature>
                <pFeature>DeviceUserID</pFeature>
                <pFeature>DeviceScanType</pFeature>
              </Category>

              <Category Name="ImageFormatControl" NameSpace="Standard">
                <pFeature>SensorWidth</pFeature>
                <pFeature>SensorHeight</pFeature>
                <pFeature>WidthMax</pFeature>
                <pFeature>HeightMax</pFeature>
                <pFeature>Width</pFeature>
                <pFeature>Height</pFeature>
                <pFeature>OffsetX</pFeature>
                <pFeature>OffsetY</pFeature>
                <pFeature>PixelFormat</pFeature>
                <pFeature>PayloadSize</pFeature>
              </Category>

              <Category Name="AcquisitionControl" NameSpace="Standard">
                <pFeature>AcquisitionMode</pFeature>
                <pFeature>AcquisitionFrameCount</pFeature>
                <pFeature>AcquisitionStart</pFeature>
                <pFeature>AcquisitionStop</pFeature>
                <pFeature>TriggerSelector</pFeature>
                <pFeature>TriggerMode</pFeature>
                <pFeature>TriggerSource</pFeature>
                <pFeature>TriggerActivation</pFeature>
                <pFeature>TriggerSoftware</pFeature>
                <pFeature>ExposureAuto</pFeature>
                <pFeature>ExposureTimeAbs</pFeature>
                <pFeature>ExposureTime</pFeature>
                <pFeature>AcquisitionFrameRateEnable</pFeature>
                <pFeature>AcquisitionFrameRateAbs</pFeature>
              </Category>

              <Category Name="AnalogControl" NameSpace="Standard">
                <pFeature>GainAuto</pFeature>
                <pFeature>GainRaw</pFeature>
              </Category>

              <Category Name="TransportLayerControl" NameSpace="Standard">
                <pFeature>TLParamsLocked</pFeature>
                <pFeature>GevStreamChannelCount</pFeature>
                <pFeature>GevSCPSPacketSize</pFeature>
                <pFeature>GevSCPD</pFeature>
                <pFeature>GevHeartbeatTimeout</pFeature>
                <pFeature>GevCurrentIPAddress</pFeature>
                <pFeature>GevTimestampTickFrequency</pFeature>
              </Category>

              <!-- DeviceControl -->
              <StringReg Name="DeviceVendorName" NameSpace="Standard">
                <Visibility>Beginner</Visibility>
                <Address>0x0048</Address>
                <Length>32</Length>
                <AccessMode>RO</AccessMode>
                <pPort>Device</pPort>
              </StringReg>

              <StringReg Name="DeviceModelName" NameSpace="Standard">
                <Visibility>Beginner</Visibility>
                <Address>0x0068</Address>
                <Length>32</Length>
                <AccessMode>RO</AccessMode>
                <pPort>Device</pPort>
              </StringReg>

              <StringReg Name="DeviceVersion" NameSpace="Standard">
                <Visibility>Beginner</Visibility>
                <Address>0x0088</Address>
                <Length>32</Length>
                <AccessMode>RO</AccessMode>
                <pPort>Device</pPort>
              </StringReg>

              <StringReg Name="DeviceID" NameSpace="Standard">
                <Visibility>Beginner</Visibility>
                <Address>0x00D8</Address>
                <Length>16</Length>
                <AccessMode>RO</AccessMode>
                <pPort>Device</pPort>
              </StringReg>

              <StringReg Name="DeviceUserID" NameSpace="Standard">
                <Visibility>Beginner</Visibility>
                <Address>0x00E8</Address>
                <Length>16</Length>
                <AccessMode>RW</AccessMode>
                <pPort>Device</pPort>
              </StringReg>

              <Enumeration Name="DeviceScanType" NameSpace="Standard">
                <Visibility>Expert</Visibility>
                <ImposedAccessMode>RO</ImposedAccessMode>
                <EnumEntry Name="Areascan" NameSpace="Standard">
                  <Value>0</Value>
                </EnumEntry>
                <pValue>DeviceScanTypeReg</pValue>
              </Enumeration>
              <IntReg Name="DeviceScanTypeReg">
                <Address>0x00010064</Address>
                <Length>4</Length>
                <AccessMode>RO</AccessMode>
                <pPort>Device</pPort>
                <Endianess>BigEndian</Endianess>
              </IntReg>

              <!-- ImageFormatControl -->
              <Integer Name="SensorWidth" NameSpace="Standard">
                <Visibility>Expert</Visibility>
                <ImposedAccessMode>RO</ImposedAccessMode>
                <Value>4096</Value>
              </Integer>

              <Integer Name="SensorHeight" NameSpace="Standard">
                <Visibility>Expert</Visibility>
                <ImposedAccessMode>RO</ImposedAccessMode>
                <Value>4096</Value>
              </Integer>

              <Integer Name="WidthMax" NameSpace="Standard">
                <Visibility>Expert</Visibility>
                <ImposedAccessMode>RO</ImposedAccessMode>
                <Value>4096</Value>
              </Integer>

              <Integer Name="HeightMax" NameSpace="Standard">
                <Visibility>Expert</Visibility>
                <ImposedAccessMode>RO</ImposedAccessMode>
                <Value>4096</Value>
              </Integer>

              <Integer Name="Width" NameSpace="Standard">
                <Visibility>Beginner</Visibility>
                <pIsLocked>TLParamsLocked</pIsLocked>
                <pValue>WidthReg</pValue>
                <Min>64</Min>
                <Max>4096</Max>
                <Inc>4</Inc>
              </Integer>
              <IntReg Name="WidthReg">
                <Address>0x00010000</Address>
                <Length>4</Length>
                <AccessMode>RW</AccessMode>
                <pPort>Device</pPort>
                <Endianess>BigEndian</Endianess>
              </IntReg>

              <Integer Name="Height" NameSpace="Standard">
                <Visibility>Beginner</Visibility>
                <pIsLocked>TLParamsLocked</pIsLocked>
                <pValue>HeightReg</pValue>
                <Min>64</Min>
                <Max>4096</Max>
                <Inc>2</Inc>
              </Integer>
              <IntReg Name="HeightReg">
                <Address>0x00010004</Address>
                <Length>4</Length>
                <AccessMode>RW</AccessMode>
                <pPort>Device</pPort>
                <Endianess>BigEndian</Endianess>
              </IntReg>

              <Integer Name="OffsetX" NameSpace="Standard">
                <Visibility>Beginner</Visibility>
                <pIsLocked>TLParamsLocked</pIsLocked>
                <pValue>OffsetXReg</pValue>
                <Min>0</Min>
                <Max>0</Max>
                <Inc>1</Inc>
              </Integer>
              <IntReg Name="OffsetXReg">
                <Address>0x00010008</Address>
                <Length>4</Length>
                <AccessMode>RW</AccessMode>
                <pPort>Device</pPort>
                <Endianess>BigEndian</Endianess>
              </IntReg>

              <Integer Name="OffsetY" NameSpace="Standard">
                <Visibility>Beginner</Visibility>
                <pIsLocked>TLParamsLocked</pIsLocked>
                <pValue>OffsetYReg</pValue>
                <Min>0</Min>
                <Max>0</Max>
                <Inc>1</Inc>
              </Integer>
              <IntReg Name="OffsetYReg">
                <Address>0x0001000C</Address>
                <Length>4</Length>
                <AccessMode>RW</AccessMode>
                <pPort>Device</pPort>
                <Endianess>BigEndian</Endianess>
              </IntReg>

              <Enumeration Name="PixelFormat" NameSpace="Standard">
                <Visibility>Beginner</Visibility>
                <pIsLocked>TLParamsLocked</pIsLocked>
                <EnumEntry Name="Mono8" NameSpace="Standard">
                  <Value>17301505</Value>
                </EnumEntry>
                <EnumEntry Name="RGB8Packed" NameSpace="Standard">
                  <Value>35127316</Value>
                </EnumEntry>
                <pValue>PixelFormatReg</pValue>
              </Enumeration>
              <IntReg Name="PixelFormatReg">
                <Address>0x00010010</Address>
                <Length>4</Length>
                <AccessMode>RW</AccessMode>
                <pPort>Device</pPort>
                <Endianess>BigEndian</Endianess>
              </IntReg>

              <IntReg Name="BytesPerPixelReg">
                <Address>0x0001006C</Address>
                <Length>4</Length>
                <AccessMode>RO</AccessMode>
                <pPort>Device</pPort>
                <Endianess>BigEndian</Endianess>
              </IntReg>

              <IntSwissKnife Name="PayloadSize" NameSpace="Standard">
                <Visibility>Expert</Visibility>
                <pVariable Name="W">Width</pVariable>
                <pVariable Name="H">Height</pVariable>
                <pVariable Name="BPP">BytesPerPixelReg</pVariable>
                <Formula>W * H * BPP</Formula>
              </IntSwissKnife>

              <!-- AcquisitionControl -->
              <Enumeration Name="AcquisitionMode" NameSpace="Standard">
                <Visibility>Beginner</Visibility>
                <EnumEntry Name="SingleFrame" NameSpace="Standard">
                  <Value>0</Value>
                </EnumEntry>
                <EnumEntry Name="MultiFrame" NameSpace="Standard">
                  <Value>1</Value>
                </EnumEntry>
                <EnumEntry Name="Continuous" NameSpace="Standard">
                  <Value>2</Value>
                </EnumEntry>
                <pValue>AcquisitionModeReg</pValue>
              </Enumeration>
              <IntReg Name="AcquisitionModeReg">
                <Address>0x00010018</Address>
                <Length>4</Length>
                <AccessMode>RW</AccessMode>
                <pPort>Device</pPort>
                <Endianess>BigEndian</Endianess>
              </IntReg>

              <Integer Name="AcquisitionFrameCount" NameSpace="Standard">
                <Visibility>Beginner</Visibility>
                <pIsLocked>TLParamsLocked</pIsLocked>
                <pValue>AcquisitionFrameCountReg</pValue>
                <Min>1</Min>
                <Max>65535</Max>
              </Integer>
              <IntReg Name="AcquisitionFrameCountReg">
                <Address>0x00010070</Address>
                <Length>4</Length>
                <AccessMode>RW</AccessMode>
                <pPort>Device</pPort>
                <Endianess>BigEndian</Endianess>
              </IntReg>

              <Command Name="AcquisitionStart" NameSpace="Standard">
                <Visibility>Beginner</Visibility>
                <pValue>AcquisitionStartReg</pValue>
                <CommandValue>1</CommandValue>
              </Command>
              <IntReg Name="AcquisitionStartReg">
                <Address>0x0001001C</Address>
                <Length>4</Length>
                <AccessMode>WO</AccessMode>
                <pPort>Device</pPort>
                <Endianess>BigEndian</Endianess>
              </IntReg>

              <Command Name="AcquisitionStop" NameSpace="Standard">
                <Visibility>Beginner</Visibility>
                <pValue>AcquisitionStopReg</pValue>
                <CommandValue>1</CommandValue>
              </Command>
              <IntReg Name="AcquisitionStopReg">
                <Address>0x00010020</Address>
                <Length>4</Length>
                <AccessMode>WO</AccessMode>
                <pPort>Device</pPort>
                <Endianess>BigEndian</Endianess>
              </IntReg>

              <Enumeration Name="TriggerSelector" NameSpace="Standard">
                <Visibility>Beginner</Visibility>
                <EnumEntry Name="FrameStart" NameSpace="Standard">
                  <Value>0</Value>
                </EnumEntry>
                <pValue>TriggerSelectorReg</pValue>
              </Enumeration>
              <IntReg Name="TriggerSelectorReg">
                <Address>0x00010040</Address>
                <Length>4</Length>
                <AccessMode>RW</AccessMode>
                <pPort>Device</pPort>
                <Endianess>BigEndian</Endianess>
              </IntReg>

              <Enumeration Name="TriggerMode" NameSpace="Standard">
                <Visibility>Beginner</Visibility>
                <EnumEntry Name="Off" NameSpace="Standard">
                  <Value>0</Value>
                </EnumEntry>
                <EnumEntry Name="On" NameSpace="Standard">
                  <Value>1</Value>
                </EnumEntry>
                <pValue>TriggerModeReg</pValue>
              </Enumeration>
              <IntReg Name="TriggerModeReg">
                <Address>0x00010024</Address>
                <Length>4</Length>
                <AccessMode>RW</AccessMode>
                <pPort>Device</pPort>
                <Endianess>BigEndian</Endianess>
              </IntReg>

              <Enumeration Name="TriggerSource" NameSpace="Standard">
                <Visibility>Beginner</Visibility>
                <EnumEntry Name="Software" NameSpace="Standard">
                  <Value>0</Value>
                </EnumEntry>
                <EnumEntry Name="Line0" NameSpace="Standard">
                  <Value>1</Value>
                </EnumEntry>
                <pValue>TriggerSourceReg</pValue>
              </Enumeration>
              <IntReg Name="TriggerSourceReg">
                <Address>0x00010028</Address>
                <Length>4</Length>
                <AccessMode>RW</AccessMode>
                <pPort>Device</pPort>
                <Endianess>BigEndian</Endianess>
              </IntReg>

              <Enumeration Name="TriggerActivation" NameSpace="Standard">
                <Visibility>Expert</Visibility>
                <EnumEntry Name="RisingEdge" NameSpace="Standard">
                  <Value>0</Value>
                </EnumEntry>
                <pValue>TriggerActivationReg</pValue>
              </Enumeration>
              <IntReg Name="TriggerActivationReg">
                <Address>0x00010050</Address>
                <Length>4</Length>
                <AccessMode>RW</AccessMode>
                <pPort>Device</pPort>
                <Endianess>BigEndian</Endianess>
              </IntReg>

              <Command Name="TriggerSoftware" NameSpace="Standard">
                <Visibility>Beginner</Visibility>
                <pValue>TriggerSoftwareReg</pValue>
                <CommandValue>1</CommandValue>
              </Command>
              <IntReg Name="TriggerSoftwareReg">
                <Address>0x0001002C</Address>
                <Length>4</Length>
                <AccessMode>WO</AccessMode>
                <pPort>Device</pPort>
                <Endianess>BigEndian</Endianess>
              </IntReg>

              <Enumeration Name="ExposureAuto" NameSpace="Standard">
                <Visibility>Beginner</Visibility>
                <EnumEntry Name="Off" NameSpace="Standard">
                  <Value>0</Value>
                </EnumEntry>
                <pValue>ExposureAutoReg</pValue>
              </Enumeration>
              <IntReg Name="ExposureAutoReg">
                <Address>0x00010044</Address>
                <Length>4</Length>
                <AccessMode>RW</AccessMode>
                <pPort>Device</pPort>
                <Endianess>BigEndian</Endianess>
              </IntReg>

              <Float Name="ExposureTimeAbs" NameSpace="Standard">
                <Visibility>Beginner</Visibility>
                <pValue>ExposureTimeAbsConv</pValue>
                <Min>10.0</Min>
                <Max>1000000.0</Max>
                <Unit>us</Unit>
              </Float>

              <Float Name="ExposureTime" NameSpace="Standard">
                <Visibility>Beginner</Visibility>
                <pValue>ExposureTimeAbsConv</pValue>
                <Min>10.0</Min>
                <Max>1000000.0</Max>
                <Unit>us</Unit>
              </Float>

              <Converter Name="ExposureTimeAbsConv">
                <FormulaTo>FROM</FormulaTo>
                <FormulaFrom>TO</FormulaFrom>
                <pValue>ExposureTimeRawReg</pValue>
              </Converter>
              <IntReg Name="ExposureTimeRawReg">
                <Address>0x00010030</Address>
                <Length>4</Length>
                <AccessMode>RW</AccessMode>
                <pPort>Device</pPort>
                <Endianess>BigEndian</Endianess>
              </IntReg>

              <Boolean Name="AcquisitionFrameRateEnable" NameSpace="Standard">
                <Visibility>Beginner</Visibility>
                <pValue>AcquisitionFrameRateEnableReg</pValue>
                <OnValue>1</OnValue>
                <OffValue>0</OffValue>
              </Boolean>
              <IntReg Name="AcquisitionFrameRateEnableReg">
                <Address>0x0001004C</Address>
                <Length>4</Length>
                <AccessMode>RW</AccessMode>
                <pPort>Device</pPort>
                <Endianess>BigEndian</Endianess>
              </IntReg>

              <Float Name="AcquisitionFrameRateAbs" NameSpace="Standard">
                <Visibility>Beginner</Visibility>
                <pValue>AcquisitionFrameRateConv</pValue>
                <Min>0.2</Min>
                <Max>120.0</Max>
                <Unit>Hz</Unit>
              </Float>
              <Converter Name="AcquisitionFrameRateConv">
                <FormulaTo>FROM * 100.0</FormulaTo>
                <FormulaFrom>TO / 100.0</FormulaFrom>
                <pValue>AcquisitionFrameRateReg</pValue>
              </Converter>
              <IntReg Name="AcquisitionFrameRateReg">
                <Address>0x00010038</Address>
                <Length>4</Length>
                <AccessMode>RW</AccessMode>
                <pPort>Device</pPort>
                <Endianess>BigEndian</Endianess>
              </IntReg>

              <!-- AnalogControl -->
              <Enumeration Name="GainAuto" NameSpace="Standard">
                <Visibility>Beginner</Visibility>
                <EnumEntry Name="Off" NameSpace="Standard">
                  <Value>0</Value>
                </EnumEntry>
                <pValue>GainAutoReg</pValue>
              </Enumeration>
              <IntReg Name="GainAutoReg">
                <Address>0x00010048</Address>
                <Length>4</Length>
                <AccessMode>RW</AccessMode>
                <pPort>Device</pPort>
                <Endianess>BigEndian</Endianess>
              </IntReg>

              <Integer Name="GainRaw" NameSpace="Standard">
                <Visibility>Beginner</Visibility>
                <pValue>GainRawReg</pValue>
                <Min>0</Min>
                <Max>100</Max>
                <Inc>1</Inc>
              </Integer>
              <IntReg Name="GainRawReg">
                <Address>0x00010034</Address>
                <Length>4</Length>
                <AccessMode>RW</AccessMode>
                <pPort>Device</pPort>
                <Endianess>BigEndian</Endianess>
              </IntReg>

              <!-- TransportLayerControl -->
              <Integer Name="TLParamsLocked" NameSpace="Standard">
                <Visibility>Invisible</Visibility>
                <pValue>TLParamsLockedReg</pValue>
                <Min>0</Min>
                <Max>1</Max>
                <Inc>1</Inc>
              </Integer>
              <IntReg Name="TLParamsLockedReg">
                <Address>0x0001003C</Address>
                <Length>4</Length>
                <AccessMode>RW</AccessMode>
                <pPort>Device</pPort>
                <Endianess>BigEndian</Endianess>
              </IntReg>

              <Integer Name="GevStreamChannelCount" NameSpace="Standard">
                <Visibility>Expert</Visibility>
                <pValue>GevStreamChannelCountReg</pValue>
              </Integer>
              <IntReg Name="GevStreamChannelCountReg">
                <Address>0x0904</Address>
                <Length>4</Length>
                <AccessMode>RO</AccessMode>
                <pPort>Device</pPort>
                <Endianess>BigEndian</Endianess>
              </IntReg>

              <Integer Name="GevSCPSPacketSize" NameSpace="Standard">
                <Visibility>Expert</Visibility>
                <pValue>GevSCPSPacketSizeReg</pValue>
                <Min>576</Min>
                <Max>9000</Max>
                <Inc>4</Inc>
              </Integer>
              <IntReg Name="GevSCPSPacketSizeReg">
                <Address>0x0D04</Address>
                <Length>4</Length>
                <AccessMode>RW</AccessMode>
                <pPort>Device</pPort>
                <Endianess>BigEndian</Endianess>
              </IntReg>

              <Integer Name="GevSCPD" NameSpace="Standard">
                <Visibility>Expert</Visibility>
                <pValue>GevSCPDReg</pValue>
                <Min>0</Min>
                <Max>1000000</Max>
              </Integer>
              <IntReg Name="GevSCPDReg">
                <Address>0x0D08</Address>
                <Length>4</Length>
                <AccessMode>RW</AccessMode>
                <pPort>Device</pPort>
                <Endianess>BigEndian</Endianess>
              </IntReg>

              <Integer Name="GevHeartbeatTimeout" NameSpace="Standard">
                <Visibility>Guru</Visibility>
                <pValue>GevHeartbeatTimeoutReg</pValue>
                <Min>500</Min>
                <Max>60000</Max>
              </Integer>
              <IntReg Name="GevHeartbeatTimeoutReg">
                <Address>0x0938</Address>
                <Length>4</Length>
                <AccessMode>RW</AccessMode>
                <pPort>Device</pPort>
                <Endianess>BigEndian</Endianess>
              </IntReg>

              <Integer Name="GevCurrentIPAddress" NameSpace="Standard">
                <Visibility>Expert</Visibility>
                <pValue>GevCurrentIPAddressReg</pValue>
              </Integer>
              <IntReg Name="GevCurrentIPAddressReg">
                <Address>0x0024</Address>
                <Length>4</Length>
                <AccessMode>RO</AccessMode>
                <pPort>Device</pPort>
                <Endianess>BigEndian</Endianess>
              </IntReg>

              <Integer Name="GevTimestampTickFrequency" NameSpace="Standard">
                <Visibility>Expert</Visibility>
                <ImposedAccessMode>RO</ImposedAccessMode>
                <Value>1000000000</Value>
              </Integer>

              <Port Name="Device" NameSpace="Standard"/>
            </RegisterDescription>
            """;
    }

    public static byte[] BuildAlignedXmlBytes(string xmlModelName = "VGC_AreaScan_Sim", string vendorName = "VirtualCam")
    {
        var raw = Encoding.UTF8.GetBytes(BuildXml(xmlModelName, vendorName));
        var rem = raw.Length % 4;
        if (rem == 0) return raw;

        var padded = new byte[raw.Length + (4 - rem)];
        Buffer.BlockCopy(raw, 0, padded, 0, raw.Length);
        for (int i = raw.Length; i < padded.Length; i++)
        {
            padded[i] = (byte)' ';
        }
        return padded;
    }

    public static List<string> ValidateAgainstCognexSchema(string xml, string xsdPath)
    {
        var errors = new List<string>();
        var schemas = new XmlSchemaSet();
        schemas.Add("http://www.genicam.org/GenApi/Version_1_1", xsdPath);

        var settings = new XmlReaderSettings
        {
            ValidationType = ValidationType.Schema,
            Schemas = schemas
        };
        settings.ValidationEventHandler += (_, e) =>
        {
            errors.Add($"[{e.Severity}] L{e.Exception?.LineNumber}:C{e.Exception?.LinePosition} {e.Message}");
        };

        using var sr = new StringReader(xml);
        using var reader = XmlReader.Create(sr, settings);
        while (reader.Read()) { }

        return errors;
    }

    private static string SanitizeCName(string input, string fallback)
    {
        if (string.IsNullOrWhiteSpace(input)) return fallback;
        var chars = input.Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_').ToArray();
        var s = new string(chars);
        if (s.Length == 0 || char.IsDigit(s[0])) s = "_" + s;
        return s;
    }

    private static string SanitizeAttr(string input, string fallback)
    {
        if (string.IsNullOrWhiteSpace(input)) return fallback;
        return System.Security.SecurityElement.Escape(input.Trim()) ?? fallback;
    }
}
