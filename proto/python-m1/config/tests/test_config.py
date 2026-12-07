"""Tests for the ED-MOZA config subsystem (M1-T3).

Run from the workspace root:  PYTHONPATH=src python3 -m unittest -v
"""

import os
import sys
import unittest

# Ensure the src tree is importable regardless of cwd.
_HERE = os.path.dirname(os.path.abspath(__file__))
SRC = os.path.abspath(os.path.join(_HERE, "..", "src"))
FIXTURES = os.path.abspath(os.path.join(_HERE, "..", "fixtures"))
CONFIGS = os.path.abspath(os.path.join(_HERE, "..", "configs"))
if SRC not in sys.path:
    sys.path.insert(0, SRC)

import edmoza.config as config  # noqa: E402


def fx(name):
    return os.path.join(FIXTURES, name)


class TestDefaultConfig(unittest.TestCase):
    def test_defaults_are_safe_and_complete(self):
        cfg = config.default_config()
        self.assertEqual(len(cfg.effects), 37)
        self.assertEqual(cfg.gain, 0.5)
        self.assertEqual(cfg.version, 1)
        # every effect enabled and well-formed by default
        for eid, eff in cfg.effects.items():
            with self.subTest(eid=eid):
                self.assertTrue(eff.enabled)
                self.assertGreaterEqual(eff.magnitude, 0.0)
                self.assertLessEqual(eff.magnitude, 1.0)

    def test_defaults_satisfy_fr40_gently(self):
        cfg = config.default_config()
        # No effect is startlingly strong by default.
        self.assertTrue(all(e.magnitude <= 0.6 for e in cfg.effects.values()))

    def test_playable_excludes_disabled(self):
        cfg = config.default_config()
        self.assertEqual(len(cfg.playable_effects()), 37)


class TestLoad(unittest.TestCase):
    def test_load_full_json(self):
        cfg = config.load(fx("valid_full.json"))
        self.assertEqual(cfg.gain, 0.7)
        self.assertEqual(cfg.telemetry_dir, "C:\\Users\\you\\fixtures\\ed-telemetry")
        fsd = cfg.effect("FSDJump")
        self.assertEqual(fsd.type, "sine")
        self.assertEqual(fsd.magnitude, 0.4)
        self.assertEqual(fsd.duration_ms, 500)
        self.assertEqual(fsd.axis, "xy")
        self.assertIsNotNone(fsd.envelope)
        self.assertEqual(fsd.envelope.attack_ms, 30)
        self.assertEqual(fsd.envelope.fade_ms, 80)
        # leftover effect fields default-fill
        self.assertEqual(fsd.period, 200)
        self.assertEqual(fsd.direction, 0)
        # explicitly disabled
        self.assertFalse(cfg.effect("DockingGranted").enabled)
        # effects not listed fall back to safe defaults (FR-40)
        self.assertEqual(cfg.effect("Overheating").magnitude, 0.30)

    def test_load_minimal_default_fill(self):
        cfg = config.load(fx("valid_minimal.json"))
        # only version given -> everything default
        self.assertEqual(cfg.gain, config.schema.DEFAULT_GAIN)
        self.assertEqual(len(cfg.effects), 37)

    def test_load_empty_object_defaults(self):
        cfg = config.load(fx("valid_empty_object.json"))
        self.assertEqual(cfg.gain, 0.5)
        self.assertIn("HullDamage", cfg.effects)

    def test_load_yaml(self):
        cfg = config.load(fx("valid.yaml"))
        self.assertEqual(cfg.gain, 0.66)
        self.assertEqual(cfg.telemetry_dir, "/tmp/telem")
        self.assertEqual(cfg.effect("HullDamage").magnitude, 0.8)

    def test_shipped_default_artifact_roundtrips(self):
        # The shipped config file must validate cleanly (acceptance).
        cfg = config.load(os.path.join(CONFIGS, "edmoza.default.json"))
        self.assertEqual(len(cfg.effects), 37)

    def test_parse_from_string(self):
        cfg = config.parse('{"gain": 0.9}')
        self.assertEqual(cfg.gain, 0.9)

    def test_load_or_default_missing_returns_defaults(self):
        cfg = config.load_or_default(os.path.join(FIXTURES, "does-not-exist.json"))
        self.assertEqual(cfg.gain, config.schema.DEFAULT_GAIN)

    def test_load_or_default_none_returns_defaults(self):
        self.assertEqual(
            config.load_or_default(None).gain, config.schema.DEFAULT_GAIN
        )

    def test_load_or_default_valid_loads(self):
        cfg = config.load_or_default(fx("valid_full.json"))
        self.assertEqual(cfg.gain, 0.7)


class TestValidationErrors(unittest.TestCase):
    def _expect_error(self, path, *needles):
        with self.assertRaises(config.ConfigLoadError) as ctx:
            config.load(fx(path))
        msg = str(ctx.exception)
        self.assertEqual(ctx.exception.__cause__.__class__, config.ConfigError)
        for n in needles:
            self.assertIn(n, msg)

    def test_gain_too_high(self):
        self._expect_error("invalid_gain_too_high.json", "gain")

    def test_gain_negative(self):
        self._expect_error("invalid_gain_negative.json", "gain")

    def test_unknown_top_key_typo_detected(self):
        # NFR-11: a typo like "gan" must be flagged, not silently ignored.
        self._expect_error(
            "invalid_unknown_top_key.json", "gan", "unknown top-level key"
        )

    def test_unknown_type(self):
        self._expect_error("invalid_unknown_type.json", "type")

    def test_bad_axis(self):
        self._expect_error("invalid_bad_axis.json", "axis")

    def test_envelope_missing_field(self):
        self._expect_error(
            "invalid_envelope_missing_fade.json", "envelope", "fade_ms"
        )

    def test_bad_enabled_type(self):
        self._expect_error("invalid_bad_enabled.json", "enabled")

    def test_effects_not_mapping(self):
        self._expect_error("invalid_effects_not_map.json", "effects")

    def test_magnitude_string_rejected(self):
        self._expect_error("invalid_magnitude_string.json", "magnitude")


class TestMalformedInput(unittest.TestCase):
    def test_malformed_json(self):
        with self.assertRaises(config.ConfigLoadError):
            config.load(fx("malformed.json"))

    def test_empty_file_message(self):
        with self.assertRaises(config.ConfigLoadError) as ctx:
            config.load(fx("empty_file.json"))
        self.assertIn("empty", str(ctx.exception))

    def test_missing_file(self):
        with self.assertRaises(config.ConfigLoadError) as ctx:
            config.load("/no/such/edmoza.json")
        self.assertIn("not found", str(ctx.exception))


class TestModelHelpers(unittest.TestCase):
    def test_effective_magnitude_scaled(self):
        eff = config.Effect(magnitude=0.5)
        self.assertAlmostEqual(eff.resolved_magnitude(0.5), 0.25)
        self.assertAlmostEqual(eff.resolved_magnitude(1.0), 0.5)

    def test_native_mapping_fr39(self):
        eff = config.Effect(magnitude=0.25)
        # SDK native 0..10000, so 0.25 * 1.0 gain -> 2500
        self.assertEqual(eff.native_magnitude(1.0), 2500)
        self.assertEqual(config.schema.to_native(1.0), 10000)
        self.assertEqual(config.schema.to_native(0.0), 0)

    def test_enable_flag_fr37(self):
        from dataclasses import replace

        cfg = config.default_config()
        all_effects = len(cfg.playable_effects())
        self.assertEqual(all_effects, 37)
        off = replace(
            cfg,
            effects={
                **cfg.effects,
                "HullDamage": replace(cfg.effect("HullDamage"), enabled=False),
            },
        )
        self.assertNotIn("HullDamage", off.playable_effects())
        self.assertEqual(len(off.playable_effects()), all_effects - 1)


class TestTelemetryResolution(unittest.TestCase):
    def test_override_wins(self):
        cfg = config.default_config()
        from dataclasses import replace

        cfg = replace(cfg, telemetry_dir="/tmp/telem")
        self.assertEqual(config.resolve_telemetry_dir(cfg), "/tmp/telem")

    def test_default_on_linux_empty(self):
        cfg = config.default_config()
        self.assertEqual(config.resolve_telemetry_dir(cfg), "")


if __name__ == "__main__":
    unittest.main(verbosity=2)