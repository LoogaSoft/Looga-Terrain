#ifndef LOOGA_GROUND_MARK_INCLUDED
#define LOOGA_GROUND_MARK_INCLUDED
// The GBuffer0 alpha (0 to 255) of a ground pixel that waits for the compute ground shading. Looga materials always have
// bit 7 (LOOGA_MATERIAL_FLAG_MARKER), and URP materials use only bits 0 to 3, so no material writes 112.
#define LOOGA_GROUND_MARK 112u
// The tiles of one camera that can shade in compute: slots 1 to LOOGA_GROUND_SLOTS - 1. Slot 0 = none.
#define LOOGA_GROUND_SLOTS 32u
// The places in the list data buffer, in words.
#define LOOGA_GROUND_COUNT_WORD 0u
#define LOOGA_GROUND_START_WORD 32u
#define LOOGA_GROUND_CURSOR_WORD 64u
#define LOOGA_GROUND_LIST_WORDS 96u
// The groups of 64 pixels in one row of a shading dispatch (a dispatch has at most 65535 groups along an axis).
#define LOOGA_GROUND_GROUP_ROW 1024u
#endif
