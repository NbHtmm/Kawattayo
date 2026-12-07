#include "protocol_codec.h"
#include <stdlib.h>
#include <string.h>

@FORMAT_TABLE@

const tl_format_info *tl_format(size_t id)
{
    return id < TL_FORMAT_COUNT ? &formats[id] : NULL;
}

void tl_u64_bytes(uint64_t value, uint8_t output[8])
{
    size_t i;
    for (i = 0; i < 8; ++i) { output[i] = (uint8_t)value; value >>= 8; }
}

tl_status tl_bytes_u64(tl_bytes input, uint64_t *value)
{
    uint64_t result = 0;
    size_t i;
    if (!value || (!input.data && input.size) || input.size > TL_MAX_WIRE_BYTES) return TL_ARGUMENT;
    for (i = 0; i < input.size; ++i) {
        if (i < 8) result |= (uint64_t)input.data[i] << (i * 8);
        else if (input.data[i]) return TL_VALUE;
    }
    *value = result;
    return TL_OK;
}

/* Strict UTF-8: reject overlong sequences, surrogate code points and > U+10FFFF. */
static int valid_utf8(const uint8_t *p, size_t n)
{
    size_t i = 0, extra, j;
    while (i < n) {
        unsigned a = p[i++];
        if (a <= 0x7F) continue;
        if (a >= 0xC2 && a <= 0xDF) extra = 1;
        else if (a >= 0xE0 && a <= 0xEF) extra = 2;
        else if (a >= 0xF0 && a <= 0xF4) extra = 3;
        else return 0;
        if (extra > n - i) return 0;
        if ((a == 0xE0 && p[i] < 0xA0) || (a == 0xED && p[i] >= 0xA0) ||
            (a == 0xF0 && p[i] < 0x90) || (a == 0xF4 && p[i] > 0x8F)) return 0;
        for (j = 0; j < extra; ++j) if ((p[i + j] & 0xC0) != 0x80) return 0;
        i += extra;
    }
    return 1;
}

static size_t magnitude_bit(const tl_field_info *f, size_t i)
{
    return f->little_endian ? i / 8 * 8 + 7 - i % 8 : f->width - 1 - i;
}

static int fits_unsigned(tl_bytes v, unsigned width)
{
    size_t full = width / 8, i = full;
    if (width % 8 && i < v.size) {
        if (v.data[i] >> (width % 8)) return 0;
        ++i;
    }
    for (; i < v.size; ++i) if (v.data[i]) return 0;
    return 1;
}

static int same_number(tl_bytes a, tl_bytes b)
{
    if (a.size > TL_MAX_WIRE_BYTES || (a.size && !a.data)) return 0;
    while (a.size && !a.data[a.size - 1]) --a.size;
    while (b.size && !b.data[b.size - 1]) --b.size;
    return a.size == b.size && (!a.size || memcmp(a.data, b.data, a.size) == 0);
}

static int greater_number(tl_bytes a, tl_bytes b)
{
    size_t i;
    if (a.size > TL_MAX_WIRE_BYTES || (a.size && !a.data)) return 0;
    while (a.size && !a.data[a.size - 1]) --a.size;
    while (b.size && !b.data[b.size - 1]) --b.size;
    if (a.size != b.size) return a.size > b.size;
    for (i = a.size; i > 0; --i) if (a.data[i - 1] != b.data[i - 1]) return a.data[i - 1] > b.data[i - 1];
    return 0;
}

static int within_limit(tl_bytes v, unsigned limit)
{
    uint64_t n;
    return !limit || (tl_bytes_u64(v, &n) == TL_OK && n <= limit);
}

static int enabled(const tl_field_info *field, const tl_bytes *values)
{
    size_t i;
    for (i = 0; i < field->condition_count; ++i) {
        const tl_condition *c = &field->conditions[i];
        if (c->greater ? !greater_number(values[c->field_index], c->expected)
                       : !same_number(values[c->field_index], c->expected)) return 0;
    }
    return 1;
}

static tl_status encode_frame(const tl_format_info *format, const tl_bytes *values, size_t count,
                              uint8_t *frame, size_t capacity, size_t *written)
{
    size_t i, j, pos = 0;
    for (i = 0; i < count; ++i) {
        const tl_field_info *f = &format->fields[i];
        uint8_t automatic[8];
        tl_bytes v = values[i];
        if (!enabled(f, values)) continue;
        if (f->length_of >= 0) {
            size_t n = values[f->length_of].size;
            if (n > format->fields[f->length_of].max_bytes) return TL_VALUE;
            tl_u64_bytes((uint64_t)n, automatic);
            v.data = automatic;
            v.size = sizeof automatic;
        }
        if (v.size > TL_MAX_WIRE_BYTES || (!v.data && v.size)) return TL_VALUE;
        if (f->kind == TL_UINT) {
            if (f->width > TL_MAX_WIRE_BYTES * 8u - pos || !fits_unsigned(v, f->width) ||
                !within_limit(v, f->repeat_limit)) return TL_VALUE;
            if (f->width > format->max_wire_bytes * 8u - pos) return TL_VALUE;
            if (f->width > capacity * 8u - pos) return TL_CAPACITY;
            for (j = 0; j < f->width; ++j, ++pos) {
                size_t k = magnitude_bit(f, j);
                if (k / 8 < v.size && (v.data[k / 8] & (1u << (k % 8))))
                    frame[pos / 8] |= (uint8_t)(0x80u >> (pos % 8));
            }
        } else {
            if ((f->length_from < 0 && v.size != f->width) || v.size > f->max_bytes ||
                (f->kind == TL_TEXT && !valid_utf8(v.data, v.size))) return TL_VALUE;
            if (v.size > format->max_wire_bytes - pos / 8) return TL_VALUE;
            if (v.size > capacity - pos / 8) return TL_CAPACITY;
            if (v.size) memcpy(frame + pos / 8, v.data, v.size);
            pos += v.size * 8;
        }
    }
    *written = pos / 8;
    return TL_OK;
}

tl_status tl_encode(size_t id, const tl_bytes *values, size_t count,
                    uint8_t *wire, size_t capacity, size_t *written)
{
    const tl_format_info *format = tl_format(id);
    if (!format || !values || !wire || !written || count != format->field_count) return TL_ARGUMENT;
    *written = 0;
    size_t limit = capacity < format->max_wire_bytes ? capacity : format->max_wire_bytes;
    if (limit == 0) return TL_CAPACITY;
    /* Keep large messages off the stack and publish output only on success. */
    uint8_t *frame = calloc(limit, 1);
    if (!frame) return TL_CAPACITY;
    tl_status status = encode_frame(format, values, count, frame, limit, written);
    if (status == TL_OK) memcpy(wire, frame, *written);
    free(frame);
    return status;
}

tl_status tl_decode_prefix(size_t id, const uint8_t *wire, size_t size,
                           tl_bytes *values, size_t count, uint8_t *storage,
                           size_t capacity, size_t *consumed)
{
    const tl_format_info *format = tl_format(id);
    size_t i, j, pos = 0, used = 0;
    if (!format || !wire || !values || !storage || !consumed || count != format->field_count) return TL_ARGUMENT;
    *consumed = 0;
    for (i = 0; i < count; ++i) {
        const tl_field_info *f = &format->fields[i];
        size_t n, next;
        if (!enabled(f, values)) {
            values[i].data = NULL;
            values[i].size = 0;
            continue;
        }
        if (f->kind == TL_UINT) {
            n = (f->width + 7u) / 8u;
            next = pos + f->width;
        } else {
            uint64_t length = f->width;
            if (f->length_from >= 0 && tl_bytes_u64(values[f->length_from], &length) != TL_OK) return TL_VALUE;
            if (length > f->max_bytes) return TL_VALUE;
            n = (size_t)length;
            next = pos + n * 8;
        }
        if (next > format->max_wire_bytes * 8u) return TL_VALUE;
        if ((next + 7) / 8 > size) return TL_TRUNCATED;
        if (n > capacity - used) return TL_CAPACITY;
        if (f->kind == TL_UINT) {
            memset(storage + used, 0, n);
            for (j = 0; j < f->width; ++j) {
                size_t bit = pos + j, k = magnitude_bit(f, j);
                if (wire[bit / 8] & (0x80u >> (bit % 8)))
                    storage[used + k / 8] |= (uint8_t)(1u << (k % 8));
            }
            {
                tl_bytes number;
                number.data = storage + used;
                number.size = n;
                if (!within_limit(number, f->repeat_limit)) return TL_VALUE;
            }
        } else {
            if (f->kind == TL_TEXT && !valid_utf8(wire + pos / 8, n)) return TL_VALUE;
            if (n) memcpy(storage + used, wire + pos / 8, n);
        }
        values[i].data = storage + used;
        values[i].size = n;
        used += n;
        pos = next;
    }
    *consumed = pos / 8;
    return TL_OK;
}

tl_status tl_decode(size_t id, const uint8_t *wire, size_t size,
                    tl_bytes *values, size_t count, uint8_t *storage, size_t capacity)
{
    size_t consumed;
    tl_status result = tl_decode_prefix(id, wire, size, values, count, storage, capacity, &consumed);
    return result == TL_OK && consumed != size ? TL_EXTRA : result;
}
