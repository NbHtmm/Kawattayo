#ifndef TRAFFICLAB_GENERATED_PROTOCOL_CODEC_H
#define TRAFFICLAB_GENERATED_PROTOCOL_CODEC_H
#include <stddef.h>
#include <stdint.h>
#ifdef __cplusplus
extern "C" {
#endif

/* Hard cap for the generated in-memory codec, even if the definition permits more. */
#define TL_MAX_WIRE_BYTES @MAX_DATA@
/* Packed UInt fields can each round up separately in decoded storage. */
#define TL_DECODE_STORAGE (TL_MAX_WIRE_BYTES + @MAX_FIELDS@)
typedef struct { const uint8_t *data; size_t size; } tl_bytes;
typedef enum { TL_UINT, TL_HEX, TL_TEXT } tl_kind;
typedef enum { TL_OK, TL_ARGUMENT, TL_VALUE, TL_TRUNCATED, TL_EXTRA, TL_CAPACITY } tl_status;

typedef struct {
    size_t field_index;
    tl_bytes expected; /* unsigned little-endian magnitude */
    int greater; /* 0: value equals expected; 1: value is greater than expected (repeat element) */
} tl_condition;

typedef struct {
    const char *name; /* UTF-8; dotted paths name nested fields */
    tl_kind kind;
    unsigned width; /* bits for UInt; bytes for fixed Hex/Text */
    int length_from; /* index of preceding UInt; -1 if fixed */
    int length_of; /* for automatic lengths, the target field; otherwise -1 */
    int little_endian; /* wire representation only */
    const tl_condition *conditions;
    size_t condition_count; /* all comparisons must be true */
    unsigned repeat_limit; /* for a repeat count: the largest allowed value; 0 otherwise */
    size_t max_bytes; /* cap for a Hex/Text field, already clamped to the runtime ceiling */
} tl_field_info;

typedef struct {
    const char *name;
    const tl_field_info *fields;
    size_t field_count;
    size_t max_wire_bytes; /* effective minimum of configured and runtime limits */
} tl_format_info;

@FORMAT_CONSTANTS@

/* Arrays are ordered as in the generated FIELD_* enums. A NULL destination
   is not a size query. All buffers must stay valid and must not overlap.
   UInt arguments are unsigned LITTLE-ENDIAN magnitude bytes (independent of
   wire endianness); size=0 means zero. Hex means raw bytes, Text means UTF-8.
   Encode ignores automatic length entries. */
const tl_format_info *tl_format(size_t format_id);
tl_status tl_encode(size_t format_id, const tl_bytes *values, size_t value_count,
                    uint8_t *wire, size_t wire_capacity, size_t *written);
/* Decoded slices borrow the caller-owned storage, not the input wire buffer.
   Inactive fields return {NULL, 0}. Do not use output fields unless the call returns TL_OK. */
tl_status tl_decode(size_t format_id, const uint8_t *wire, size_t wire_size,
                    tl_bytes *values, size_t value_count, uint8_t *storage, size_t storage_capacity);
/* Decode one frame from the front of an accumulated stream buffer. On
   TL_TRUNCATED append more bytes before retrying; TL_OK sets consumed. */
tl_status tl_decode_prefix(size_t format_id, const uint8_t *wire, size_t wire_size,
                           tl_bytes *values, size_t value_count, uint8_t *storage,
                           size_t storage_capacity, size_t *consumed);

@NAMED_TYPES@

/* Convenient portable bridge for UInt values of up to 64 bits. */
void tl_u64_bytes(uint64_t value, uint8_t output[8]);
tl_status tl_bytes_u64(tl_bytes input, uint64_t *value);

#ifdef __cplusplus
}
#endif
#endif
