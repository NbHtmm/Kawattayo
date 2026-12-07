# TrafficLab: multi-language codecs

The original definition is in protocol.tlproto.json. One wire format, three independent outputs. There is no common DLL or network code here.
TCP and UDP do not define the message payload. For UDP pass one datagram to Decode.
For TCP use ReadFrame, read_frame, or buffer data with tl_decode_prefix until one frame is complete.

- **C#**: Add csharp/ProtocolCodec.g.cs to a .NET 8 or later project. Call TrafficLab.Generated.ProtocolCodec.Encode or Decode.
  UInt is a decimal or 0x hexadecimal string, Hex a hexadecimal string, Text a string. Describe(format) lists the fields.
- **Python**: Import python/protocol_codec.py. Call encode(format_name, values), decode(format_name, data), or read_frame(format_name, stream).
  UInt is an int, Hex is bytes, Text is str. fields(format_name) describes the message.
- **C/C++**: Compile c/protocol_codec.c as C and include c/protocol_codec.h, which also works from C++.
  On Windows, run c/build-windows.cmd from a Visual Studio Developer Command Prompt to build protocol_codec.lib (/MT);
  compile for the same architecture and use compatible CRT options in the consumer.
  Pass the generated TL_FORMAT_* ID and an array of tl_bytes indexed by TL_FIELD_* constants. Encode accepts unsigned
  little-endian magnitude bytes for UInt regardless of wire endianness; Text is UTF-8, Hex is raw bytes.
  tl_u64_bytes and tl_bytes_u64 handle small integers. tl_format provides field metadata.
  Keep the header and library from the same export: integer IDs are assigned by declaration order.
  Allocate large wire buffers, decoded storage, and field or message arrays on the heap (or in static storage), not on a thread stack.

With named metadata, the export also contains nested named structs/classes and encode/decode helpers.
Example: C/C++ tl_msg_StatusReport, C# ProtocolMessages.StatusReport, Python StatusReport.
In C initialize input structs to zero; members use tl_bytes as in the generic API. C# uses the same
field-value strings as the generic API. Python named fields use int, str or bytes. Inactive fields are
unset on decode (null/None or an empty C slice). All helpers call the same generic codecs.

Repeats use indexed paths such as items[0].id: C# exposes arrays, C fixed-size arrays and Python lists.
With a count field, only the first count elements are sent; a count above the maximum is rejected.
Nested members use dotted paths. Automatic length fields are calculated in bytes. Inactive fields are ignored during encode and omitted on decode (C returns an empty slice with a NULL pointer). Buffers and framing details are in the C header.
C and Python do not set socket timeouts; configure them in your caller. No application or scenario rules are exported.
