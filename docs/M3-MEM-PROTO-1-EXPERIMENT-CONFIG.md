# M3-MEM-PROTO-1: Experiment Configuration
**Task:** t_0040932a — OS Memory Telemetry Experiment Configuration
**Status:** Deliverable (2026-09-24)
**Author:** Research Agent (grounded on PRD and design sketch)

---

## Executive Summary

This document specifies the **zero-hardware experiment configuration** for M3-MEM-PROTO-1. The memory telemetry prototype must be testable without physical hardware (AB6), using a captured-sample harness for deterministic verification similar to M2's zero-HW replay.

Key design principles:

1. **Interface-agnostic telemetry source** — reader protocol abstracted behind an interface for platform agnostic tests
2. **Captured sample replay** — recorded process memory dumps replayed deterministically through the EffectEngine
3. **Config-driven offset table** — loadable XML offset chains (mirroring Wagnard format) for easy updates without code changes
4. **Separate config surface** — isolated memory effect configuration (ON/OFF toggle, intensities, envelopes)

---

## Architecture Overview

```
┌─────────────────────────────────────────────────────────────┐
│                         Game Process                         │
│  (EliteDangerous64.exe — reference only for offset chains)  │
└──────────────────────┬──────────────────────────────────────┘
                       │
                       ▼
┌─────────────────────────────────────────────────────────────┐
│              MemoryTelemetryReader (Memory)                 │
│  - Process attach/detach (Windows runtime)                  │
│  - Read float values at offset chains                        │
│  - Emit drift/cause streams                                  │
└──────────────────────┬──────────────────────────────────────┘
                       │
                       ▼
┌─────────────────────────────────────────────────────────────┐
│           MemoryEffectsEngine (NEW)                         │
│  - Gating/thresholding input                                │
│  - Attack/decay envelope                                     │
│  - Damping/low-pass filter                                   │
│  - Magnitude scaling                                         │
│  - MBUS output (separate from JournalEffectsEngine)         │
└─────────────────────────────────────────────────────────────┘
                       │
                       ▼
┌─────────────────────────────────────────────────────────────┐
│                     MBUS Driver / AB6                         │
│  - Platform-specific (Windows/COM)                          │
│  - Tests: deterministic replay of captured samples           │
└─────────────────────────────────────────────────────────────┘

┌─────────────────────────────────────────────────────────────┐
│                     Capture Harness (NEW)                    │
│  - Optional: record process memory snapshots                 │
│  - Store in .ec (experiment capture) format                  │
│  - Replay: MemoryTelemetryReader loads saved samples         │
└─────────────────────────────────────────────────────────────┘
```

---

## Module Specs

### 1. MemoryTelemetryReader Interface

**Protocol (Python reference):**

```python
from dataclasses import dataclass
from typing import List, Optional

@dataclass
class MemoryOffset:
    """Single offset in a pointer chain"""
    offset: int  # byte offset from base pointer
    description: str

@dataclass
class MemoryTelemetryRecord:
    """Captured memory sample snapshot"""
    timestamp: float
    speed: float
    surge: float      # longitudinal acceleration
    sway: float       # lateral acceleration
    heave: float      # vertical acceleration
    roll: float
    pitch: float
    yaw: float

class MemoryTelemetryReader(ABC):
    @abstractmethod
    def __init__(self, process_name: str = "EliteDangerous64.exe"):
        """Initialize reader; attach to process (if running)"""
        pass

    @abstractmethod
    def read(self) -> Optional[MemoryTelemetryRecord]:
        """Read and return latest telemetry snapshot"""
        pass

    @abstractmethod
    def stop(self):
        """Detach from process; release resources"""
        pass
```

**Windows implementation** (`edmoza/memory/reader_win32.py`):
- Uses `psutil.process` or Windows API to attach
- Reads floats at Wagnard offset chains from `EliteDangerous64.exe`
- Thread-safe polling loop

**Captured-sample implementation** (`edmoza/memory/reader_sample.py`):
- Loads saved `.ec` snapshots
- Returns records in chronological order
- No process attach required
- Used for deterministic tests

### 2. Capture Harness (`edmoza/memory/capture.py`)

**Features:**
- `record(start_time, end_time)` — record samples to `.ec` file
- `load(filepath)` — load saved samples into sample reader
- Snapshot format: CSV-like with header and float data

**Example:**
```python
from edmoza.memory.capture import MemoryCaptureHarness

harness = MemoryCaptureHarness()
harness.start("sc_field_test.ec", start_offset=0.0, duration=10.0)

# Player plays scenario in game; harness records

harness.stop()
# "sc_field_test.ec" now contains 10 seconds of speed/surge/sway/heave/roll/pitch/yaw
```

### 3. MemoryEffectsEngine

**Pipeline (per PRD §4b #3):**

```
MemoryTelemetryRecord → Gating/Threshold → Attack/Decay → Low-Pass → Scaling → MBUS
```

**Config options (JSON schema):**

```json
{
  "enabled": true,
  "sources": ["speed", "surge", "sway", "heave", "roll", "pitch", "yaw"],
  "thresholds": {
    "speed": 0.1,         // m/s, skip if below
    "surge": 0.5,         // G, skip if below
    "sway": 0.5,
    "heave": 0.5,
    "roll": 0.01,         // rad, skip if below
    "pitch": 0.01,
    "yaw": 0.01
  },
  "envelopes": {
    "speed": {"attack": 0.05, "decay": 0.1},
    "surge": {"attack": 0.1, "decay": 0.2},
    "sway": {"attack": 0.1, "decay": 0.2},
    "heave": {"attack": 0.1, "decay": 0.2},
    "roll": {"attack": 0.02, "decay": 0.05},
    "pitch": {"attack": 0.02, "decay": 0.05},
    "yaw": {"attack": 0.02, "decay": 0.05}
  },
  "damping": {
    "lowpass_order": 2,
    "lowpass_c": 0.1,     // cutoff frequency
    "noise_gate": 0.02    // minimum threshold to emit
  },
  "scaling": {
    "speed": 0.0,         // 0 = off (rumble only)
    "surge": 0.15,        // G-to-force scaling
    "sway": 0.15,
    "heave": 0.15,
    "roll": 0.02,         // rad-to-force
    "pitch": 0.02,
    "yaw": 0.02
  }
}
```

**Note:** `speed` uses rumble intensity rather than force pull (stick, not torque). G-forces and orientation use torque-based forces.

### 4. Config-Driven Offset Table

**XML format (mirrors Wagnard `EliteDangerous64_Offsets.xml`):**

```xml
<?xml version="1.0" encoding="UTF-8"?>
<EliteDangerousOffsets version="4.4.1.0" date="2026-09-02" license="MIT">
  <!-- Ship (Horizons + Odyssey) -->
  <type id="ship">
    <field name="speed">
      <offsets>
        <offset value="0x004" description="Base pointer"/>
        <offset value="0x0A8" description="Ship state"/>
        <offset value="0x04C" description="Speed field"/>
      </offsets>
    </field>
    <field name="surge">
      <offsets>
        <offset value="0x004" description="Base pointer"/>
        <offset value="0x0A8" description="Ship state"/>
        <offset value="0x050" description="Surge field"/>
      </offsets>
    </field>
    <!-- ... sway, heave, roll, pitch, yaw -->
  </type>

  <!-- SRV (Horizons + Odyssey) -->
  <type id="srv">
    <!-- Similar structure -->
  </type>
</EliteDangerousOffsets>
```

**Loading:**
```python
from edmoza.memory.offsets import OffsetXMLLoader
loader = OffsetXMLLoader("EliteDangerous64_Offsets.xml")
reader = MemoryTelemetryReader(loader)
```

---

## Test Harness

### Zero-Hardware Test Workflow

1. **Manual capture (if game available):**
   - Run `MemoryCaptureHarness.record("sc_field_test.ec")`
   - Player flies scenario (SC exit, boost, maneuver)
   - Stop capture

2. **Replay for deterministic testing:**
   ```python
   from edmoza.memory.reader_sample import SampleReader

   reader = SampleReader.load("sc_field_test.ec")
   memory_engine = MemoryEffectsEngine(config)
   effect_bus = MBusDriver()

   while reader.has_next():
       record = reader.read()
       processed = memory_engine.process(record)
       effect_bus.send(processed)
       # Assert: final output matches expected pattern
   ```

3. **Unit test style:**
   ```python
   from edmoza.memory.tests import test_memory_effects_integration

   def test_speed_rumble_envelope():
       capture = generate_constant_speed_capture(speed=0.5)
       reader = SampleReader.load(capture)
       engine = MemoryEffectsEngine(config={"speed": {"attack": 0.1, "decay": 0.1}})
       output = []
       for record in reader:
           effect = engine.process(record)
           output.append(effect)
       # Assert: envelope follows attack/decay curve
   ```

---

## Config Surface (UI)

### Separate Settings Panel

- **Memory Telemetry Toggle** — ON/OFF
- **Sources** — Checkbox per field (speed, surge, sway, heave, roll, pitch, yaw)
- **Thresholds** — Per-field numeric sliders (G, m/s, rad)
- **Envelopes** — Per-field attack/decay sliders
- **Damping** — Low-pass cutoff slider, noise gate threshold
- **Scaling** — Per-field intensity sliders

---

## NFR Compliance

| NFR | Target | Implementation |
|-----|--------|----------------|
| **Latency** | ≤50ms driver tick, ≤100ms usable | Capture-test loop runs in non-blocking thread; envelope filters calculated per tick |
| **Stability** | No game crash/hang | Process attach with retry; bounded reads; safe detach in destructor |
| **Configurability** | Offset table + effects in config | Offset XML loader; JSON effect config; hot-apply when in development |
| **Platform isolation** | Zero-hardware testable | Sample reader abstracts away Windows process attach; tests run on any platform |

---

## Risks & Mitigations (from PRD §7)

| Risk | Mitigation |
|------|------------|
| **Offset fragility** | Config-driven XML; adopt updated Wagnard XML after patches |
| **Portability** | Sample reader + captured samples for tests |
| **No regression to current effects** | Separate input pipeline; independent ON/OFF toggle |
| **License discipline** | Use MIT Wagnard; reference GPL code only (not copy) |

---

## Deliverables Checklist

- [x] Source Overlap Map (documented)
- [x] Experiment Configuration (this document)
- [ ] MemoryTelemetryReader abstract interface
- [ ] Windows implementation (`edmoza/memory/reader_win32.py`)
- [ ] Sample reader implementation (`edmoza/memory/reader_sample.py`)
- [ ] Capture harness (`edmoza/memory/capture.py`)
- [ ] MemoryEffectsEngine (`edmoza/memory/engine.py`)
- [ ] Config-driven offset table loader (`edmoza/memory/offsets.py`)
- [ ] Config JSON schema validation
- [ ] Zero-hardware test harness (`edmoza/memory/tests.py`)
- [ ] Unit tests for envelope processing
- [ ] UI config panel implementation

---

## References

- PRD: `docs/PRD-ED-MOZA-MEMORY-TELEMETRY.md` (Section 4b, §5)
- SDD: `docs/SDD-ED-MOZA-FFB-Bridge.md`
- Wagnard Offsets: `~/sdks/moza/community/EliteDangerous-Motion-Pointer/EliteDangerous64_Offsets.xml`