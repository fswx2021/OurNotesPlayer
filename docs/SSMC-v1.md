# SSMC v1 format notes

This document records the clean-room observations used by the parser. It describes the files supplied separately by the user; no original implementation was used.

## Container

All integers and floating-point values are little-endian.

| Offset | Size | Type | Meaning |
|---:|---:|---|---|
| 0 | 4 | bytes | ASCII `SSMC` |
| 4 | 2 | uint16 | version, currently `1` |
| 6 | 8 | uint64 | record count |
| 14 | 2 | bytes | reserved |
| 16 | `count × 48` | records | note records |

The exact file size is `16 + count × 48`.

## Record

| Offset | Size | Type | Observed meaning |
|---:|---:|---|---|
| 0 | 8 | double | timestamp in seconds |
| 8 | 8 | double | normalized horizontal anchor |
| 16 | 8 | double | normalized note width |
| 24 | 8 | double | direction in radians, or NaN |
| 32 | 4 | int32 | note kind |
| 36 | 4 | int32 | previous record index, or `-1` |
| 40 | 4 | int32 | next record index, or `-1` |
| 44 | 4 | int32 | chain/start index, or `-1` |

Observed kinds across the supplied 344 charts:

| Kind | Count | Interpretation used by this project |
|---:|---:|---|
| 0 | 204702 | slide path point |
| 1 | 66009 | tap |
| 3 | 22988 | slide start |
| 4 | 20656 | slide end |
| 11 | 200 | directional slide start |
| 12 | 2532 | directional slide end |
| 13 | 6723 | standalone flick |

Kinds 3/11 link through zero or more kind-0 path records to kinds 4/12. The record array is not globally sorted by timestamp; graph links define slide topology.

## Coordinate mapping

The supplied default calibration implies:

```text
screenX = laneLeft + clamp(position, 0, 1) × (laneRight - laneLeft)
screenY = judgmentY
```

For the current 1920×1080 profile, `laneLeft=155.1`, `laneRight=1764.6`, and `judgmentY=895.5` map the normalized chart coordinates to the calibrated playfield. The legacy 1280×720 profile used `laneLeft=105`, `laneRight=1177`, and `judgmentY=597`.

Direction values observed are primarily `0`, `π/2`, and `π`. Screen-space flick displacement is calculated as:

```text
dx =  cos(direction) × distance
dy = -sin(direction) × distance
```

This document intentionally separates confirmed binary layout from device-specific gesture policy.
