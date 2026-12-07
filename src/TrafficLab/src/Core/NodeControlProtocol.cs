using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TrafficLab;

internal sealed class NodeControlRequest
{
    public int Version { get; set; } = 1;
    public int Id { get; set; }
    public string Operation { get; set; }
    public bool? Paused { get; set; }
    public int? IntervalMs { get; set; }
    public string Data { get; set; }
    public int? Destination { get; set; }
    public string Text { get; set; }
    public string Hex { get; set; }
    public string FormatName { get; set; }
    public Dictionary<string, string> Fields { get; set; }
}

internal sealed class NodeControlResponse
{
    public int Version { get; set; } = 1;
    public int Id { get; set; }
    public bool Success { get; set; }
    public string Operation { get; set; }
    public string ErrorCode { get; set; }
    public string Error { get; set; }
    public bool Paused { get; set; }
    public int TcpPort { get; set; }
    public int UdpPort { get; set; }
    public List<NodeControlDestination> Destinations { get; set; }
    public int? BytesSent { get; set; }
    public bool? GuiVisible { get; set; }
    public bool? Running { get; set; }
    public bool? Ready { get; set; }
    public int? ProcessId { get; set; }
    public int? HostProcessId { get; set; }
}

internal sealed class NodeControlDestination
{
    public string Protocol { get; set; }
    public string Address { get; set; }
    public int Port { get; set; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, MaxDepth = 12,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(NodeControlRequest))]
[JsonSerializable(typeof(NodeControlResponse))]
internal sealed partial class NodeControlJson : JsonSerializerContext { }

/// @brief パイプの電文とは独立した制御API。GUIもこの契約を共有する。
internal interface INodeControl
{
    void ReadStatus(NodeControlResponse response, bool includeDestinations);
    void Apply(bool? paused, int? intervalMs, string data);
    int SendOnce(NodeControlRequest request);
    void Reload();
    void ResetManualConnections();
}

internal static class NodeControlProtocol
{
    internal const int MaxLineLength = Format.MaxData * 6 + 1024;

    internal static bool Handle(string line, INodeControl node, out string reply)
    {
        var result = new NodeControlResponse();
        bool shutdown = false;
        try
        {
            if (line.Length > MaxLineLength)
                throw new InvalidDataException("制御メッセージが長すぎます。");
            var request = JsonSerializer.Deserialize(line, NodeControlJson.Default.NodeControlRequest);
            if (request == null) throw new InvalidDataException("制御メッセージが空です。");
            result.Id = request.Id;
            result.Operation = request.Operation;
            if (request.Version != 1 || request.Id < 1)
                throw new InvalidDataException("version は 1、id は正の整数を指定してください。");

            switch (request.Operation)
            {
                case "status": break;
                case "pause": node.Apply(true, null, null); break;
                case "resume": node.Apply(false, null, null); break;
                case "apply": node.Apply(request.Paused, request.IntervalMs, request.Data); break;
                case "sendOnce":
                case "sendStep": result.BytesSent = node.SendOnce(request); break;
                case "resetManual": node.ResetManualConnections(); break;
                case "reload": node.Reload(); break;
                case "shutdown": shutdown = true; break;
                default:
                    result.ErrorCode = "unknown_operation";
                    throw new InvalidDataException("未対応の制御操作です。");
            }
            result.Success = true;
            node.ReadStatus(result, request.Operation is "status" or "reload");
        }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidDataException or ArgumentException or FormatException
            or OverflowException or InvalidOperationException or UnauthorizedAccessException or System.Net.Sockets.SocketException
            or OperationCanceledException or KeyNotFoundException)
        {
            result.ErrorCode ??= ex is System.Net.Sockets.SocketException or OperationCanceledException ? "transport_error" : "invalid_request";
            result.Error = ex.Message;
            node.ReadStatus(result, false);
        }
        reply = JsonSerializer.Serialize(result, NodeControlJson.Default.NodeControlResponse);
        return shutdown && result.Success;
    }
}
