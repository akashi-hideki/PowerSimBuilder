#!/usr/bin/env python3
"""Tests for python_runtime.live_plot (Method A plt.ion + Method B PSB_LIVE stream)."""

from __future__ import annotations

import io
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
SRC = ROOT / "src"
if str(SRC) not in sys.path:
    sys.path.insert(0, str(SRC))

from python_runtime import Component  # noqa: E402
from python_runtime.live_plot import LivePlotSession, _split_sizes, parse_live_packet  # noqa: E402


class _DummyComp(Component):
    def __init__(self, name="comp"):
        super().__init__(name, "Dummy")
        self.outputs["y"] = 0.0


def test_parse_live_packet_and_stream_emission(monkeypatch):
    buf = io.StringIO()
    monkeypatch.setattr(sys, "stdout", buf)

    cfg = {
        "signals": [{"name": "c_y", "component": "c", "port": "y", "enabled": True}],
        "global_settings": {"live_plot": False, "live_interval_s": 0.0},
    }
    sess = LivePlotSession(cfg, t_end=10.0, stream=True, live_mpl=False, interval_s=0.0)
    c = _DummyComp("c")
    c.outputs["y"] = 42.5
    sess.update(2.5, {"c": c}, force=True)
    sess.finish()

    lines = [ln for ln in buf.getvalue().splitlines() if ln.strip()]
    assert len(lines) == 2
    p0 = parse_live_packet(lines[0])
    p1 = parse_live_packet(lines[1])
    assert p0 is not None and p1 is not None
    assert p0["t"] == 2.5
    assert p0["pct"] == 25.0
    assert p0["signals"]["c_y"] == 42.5
    assert p0["done"] is False
    assert p1["done"] is True
    assert p1["pct"] == 100.0
    assert parse_live_packet("Simulation completed") is None


def test_live_plot_decimation_keeps_bounded_points():
    cfg = {"signals": [{"name": "c_y", "component": "c", "port": "y", "enabled": True}]}
    sess = LivePlotSession(
        cfg, t_end=10.0, stream=False, live_mpl=True, max_points=60, interval_s=999.0
    )
    # Prevent actual matplotlib GUI creation; force internal sampling path directly
    sess._mpl_failed = True
    c = _DummyComp("c")
    for k in range(300):
        c.outputs["y"] = float(k)
        sess.update(k * 0.01, {"c": c}, force=False)
    assert len(sess._times) <= 120
    assert sess._decimate_stride >= 2


def test_live_plot_matplotlib_ion_aborts_cleanly_when_window_closed(monkeypatch):
    class _FakeFig:
        number = 7

        class _Canvas:
            def draw_idle(self):
                pass

            def flush_events(self):
                pass

        canvas = _Canvas()

        def suptitle(self, _):
            pass

        def tight_layout(self, **_):
            pass

    class _FakeAx:
        def plot(self, *_a, **_kw):
            class _Line:
                def set_data(self, _x, _y):
                    pass

            return (_Line(),)

        def set_title(self, *_a, **_kw):
            pass

        def grid(self, *_a, **_kw):
            pass

        def set_ylim(self, *_a, **_kw):
            pass

        def set_xlabel(self, *_a, **_kw):
            pass

        def relim(self):
            pass

        def autoscale_view(self):
            pass

    class _FakeAxGrid:
        def __getitem__(self, _idx):
            return [_FakeAx()]

    open_state = {"alive": True}
    calls = {"closed": 0}

    class _FakePyplot:
        def ion(self):
            pass

        def ioff(self):
            pass

        def subplots(self, *_a, **_kw):
            return _FakeFig(), _FakeAxGrid()

        def show(self, block=False):
            pass

        def fignum_exists(self, _num):
            return open_state["alive"]

        def close(self, _fig):
            calls["closed"] += 1

    import matplotlib

    monkeypatch.setattr(matplotlib, "get_backend", lambda: "TkAgg")
    monkeypatch.setitem(sys.modules, "matplotlib.pyplot", _FakePyplot())

    cfg = {"signals": [{"name": "c_y", "component": "c", "port": "y", "enabled": True}]}
    sess = LivePlotSession(cfg, t_end=10.0, stream=False, live_mpl=True, interval_s=0.0)
    c = _DummyComp("c")

    sess.update(0.0, {"c": c}, force=True)
    assert sess.aborted is False

    # Simulate user closing the Matplotlib window early
    open_state["alive"] = False
    sess.update(1.0, {"c": c}, force=True)
    assert sess.aborted is True
    sess.finish()
    assert calls["closed"] == 0  # already closed by user


def test_live_plot_groups_four_signals_into_single_graph(monkeypatch):
    subplot_calls = []

    class _FakeFig:
        number = 9

        class _Canvas:
            def draw_idle(self):
                pass

            def flush_events(self):
                pass

        canvas = _Canvas()

        def suptitle(self, _):
            pass

        def subplots_adjust(self, **_):
            pass

    class _FakeAx:
        def __init__(self):
            self.patch = type("_P", (), {"set_visible": lambda *_: None})()
            self.yaxis = type(
                "_Y",
                (),
                {"set_ticks_position": lambda *_: None, "set_label_position": lambda *_: None},
            )()
            self.spines = {
                s: type(
                    "_S",
                    (),
                    {
                        "set_visible": lambda *_: None,
                        "set_position": lambda *_: None,
                        "set_color": lambda *_: None,
                    },
                )()
                for s in ("left", "right", "top")
            }

        def twinx(self):
            return _FakeAx()

        def plot(self, *_a, **_kw):
            return (type("_Line", (), {"set_data": lambda *_: None})(),)

        def grid(self, *_a, **_kw):
            pass

        def tick_params(self, *_a, **_kw):
            pass

        def set_ylabel(self, *_a, **_kw):
            pass

        def set_xlabel(self, *_a, **_kw):
            pass

        def legend(self, *_a, **_kw):
            pass

        def relim(self):
            pass

        def autoscale_view(self, **_kw):
            pass

    class _FakeAxGrid:
        def __init__(self, nrows):
            self._rows = [_FakeAx() for _ in range(nrows)]

        def __getitem__(self, _idx):
            return self._rows

    class _FakePyplot:
        def ion(self):
            pass

        def ioff(self):
            pass

        def subplots(self, nrows, ncols, **_kw):
            subplot_calls.append((nrows, ncols))
            return _FakeFig(), _FakeAxGrid(nrows)

        def show(self, **_kw):
            pass

        def fignum_exists(self, _):
            return True

        def close(self, _):
            pass

    import matplotlib

    monkeypatch.setattr(matplotlib, "get_backend", lambda: "TkAgg")
    monkeypatch.setitem(sys.modules, "matplotlib.pyplot", _FakePyplot())

    cfg4 = {
        "signals": [
            {"name": f"s{i}", "component": "c", "port": "y", "enabled": True} for i in range(4)
        ],
        "global_settings": {"layout": "multiaxis", "max_per_graph": 4},
    }
    s4 = LivePlotSession(cfg4, t_end=5.0, stream=False, live_mpl=True, interval_s=0.0)
    c = _DummyComp("c")
    s4.update(0.0, {"c": c}, force=True)
    assert subplot_calls[-1] == (1, 1)  # 4 signals overlaid in 1 graph
    assert len(s4._signal_axes) == 4

    cfg5 = {
        "signals": [
            {"name": f"s{i}", "component": "c", "port": "y", "enabled": True} for i in range(5)
        ],
        "global_settings": {"layout": "multiaxis", "max_per_graph": 4},
    }
    s5 = LivePlotSession(cfg5, t_end=5.0, stream=False, live_mpl=True, interval_s=0.0)
    s5.update(0.0, {"c": c}, force=True)
    assert subplot_calls[-1] == (2, 1)  # >4 signals split cleanly (4+1)


def test_should_suppress_final_show(monkeypatch):
    from python_runtime.live_plot import should_suppress_final_show

    for k in ("PSB_SUPPRESS_FINAL_SHOW", "PSB_LIVE_STREAM", "PSB_LIVE_PLOT"):
        monkeypatch.delenv(k, raising=False)
    assert should_suppress_final_show() is False

    monkeypatch.setenv("PSB_LIVE_STREAM", "1")
    assert should_suppress_final_show() is True


def test_live_plot_control_file_pause_resume_and_graceful_stop(tmp_path, monkeypatch):
    import threading

    ctrl = tmp_path / "ctrl.txt"
    ctrl.write_text("pause", encoding="utf-8")
    monkeypatch.setenv("PSB_CONTROL_FILE", str(ctrl))

    cfg = {
        "signals": [{"name": "c_y", "component": "c", "port": "y", "enabled": True}],
        "global_settings": {"live_plot": False, "live_interval_s": 0.0},
    }
    sess = LivePlotSession(cfg, t_end=10.0, stream=True, live_mpl=False, interval_s=0.0)
    c = _DummyComp("c")
    c.outputs["y"] = 12.0

    def _resume_soon():
        import time

        time.sleep(0.12)
        ctrl.write_text("run", encoding="utf-8")

    th = threading.Thread(target=_resume_soon, daemon=True)
    th.start()
    assert sess.update(1.0, {"c": c}, force=True) is True
    assert sess.aborted is False
    th.join(timeout=2.0)

    ctrl.write_text("stop", encoding="utf-8")
    assert sess.update(2.0, {"c": c}, force=True) is False
    assert sess.aborted is True


def test_live_plot_interactive_pause_resume_and_stop_button(monkeypatch):
    class _FakeCanvas:
        def __init__(self):
            self.handlers = {}

        def mpl_connect(self, name, fn):
            self.handlers[name] = fn
            return len(self.handlers)

        def draw_idle(self):
            pass

        def flush_events(self):
            pass

    class _FakeFig:
        number = 12

        def __init__(self):
            self.canvas = _FakeCanvas()
            self.titles = []

        def suptitle(self, t):
            self.titles.append(t)

        def subplots_adjust(self, **_):
            pass

    class _FakeAx:
        def plot(self, *_a, **_kw):
            return (type("_L", (), {"set_data": lambda *_: None})(),)

        def grid(self, *_a, **_kw):
            pass

        def set_xlabel(self, *_a, **_kw):
            pass

        def legend(self, *_a, **_kw):
            pass

        def relim(self):
            pass

        def autoscale_view(self, **_kw):
            pass

    class _FakePyplot:
        def ion(self):
            pass

        def ioff(self):
            pass

        def subplots(self, *_a, **_kw):
            return _FakeFig(), [[_FakeAx()]]

        def show(self, **_kw):
            pass

        def fignum_exists(self, _):
            return True

        def close(self, _):
            pass

    import matplotlib

    monkeypatch.setattr(matplotlib, "get_backend", lambda: "TkAgg")
    monkeypatch.setitem(sys.modules, "matplotlib.pyplot", _FakePyplot())

    cfg = {"signals": [{"name": "c_y", "component": "c", "port": "y", "enabled": True}]}
    sess = LivePlotSession(cfg, t_end=10.0, stream=False, live_mpl=True, interval_s=0.0)
    c = _DummyComp("c")
    assert sess.update(0.0, {"c": c}, force=True) is True

    # Pause via interactive toggle, then resume asynchronously from another thread
    sess._toggle_pause()
    assert sess._paused is True

    import threading
    import time

    def _resume():
        time.sleep(0.1)
        sess._toggle_pause()

    th = threading.Thread(target=_resume, daemon=True)
    th.start()
    assert sess.update(1.0, {"c": c}, force=True) is True
    assert sess._paused is False
    th.join(timeout=2.0)

    # Stop via Stop button keeps figure reference until closed, whereas close_event clears it
    sess._request_stop()
    assert sess.aborted is True and sess._stop_via_button is True
    sess.finish(keep_open=True)
    assert sess._fig is not None  # stays visible on screen for inspection after Stop button
    sess._fig.canvas.handlers["close_event"](None)
    assert sess._stop_via_button is False


def test_live_plot_supports_input_section_and_disabled_signals() -> None:
    cfg = {
        "signals": [
            {"name": "out_y", "component": "c", "port": "y", "section": "outputs", "enabled": True},
            {"name": "in_u", "component": "c", "port": "u", "section": "inputs", "enabled": True},
            {"name": "hidden", "component": "c", "port": "z", "section": "outputs", "enabled": False},
        ]
    }
    sess = LivePlotSession(cfg, t_end=2.0, stream=False, live_mpl=False, interval_s=0.0)
    c = _DummyComp("c")
    c.inputs = {"u": 42.5}
    c.outputs["y"] = 12.25
    c.outputs["z"] = 999.0
    vals = sess._sample_signals(0.5, {"c": c})
    assert vals == {"out_y": 12.25, "in_u": 42.5}


def test_live_plot_resolves_nested_subsystem_child_signals() -> None:
    from python_runtime.live_plot import lookup_logged_signal, snapshot_component

    inner = _DummyComp("PID Controller")
    inner.inputs = {"setpoint": 200.0}
    inner.outputs = {"control": 0.75}

    outer = _DummyComp("oven_sub")
    outer.outputs = {"temp": 145.0}
    outer._pid_controller = inner

    cfg = {
        "signals": [
            {"name": "top_out", "component": "oven_sub", "port": "temp", "section": "outputs", "enabled": True},
            {
                "name": "inner_ctrl",
                "component": "oven_sub/pid controller",
                "port": "control",
                "section": "outputs",
                "enabled": True,
            },
            {
                "name": "inner_sp",
                "component": "oven_sub/pid controller",
                "port": "setpoint",
                "section": "inputs",
                "enabled": True,
            },
        ]
    }
    sess = LivePlotSession(cfg, t_end=2.0, stream=False, live_mpl=False, interval_s=0.0)
    vals = sess._sample_signals(0.5, {"oven_sub": outer})
    assert vals == {"top_out": 145.0, "inner_ctrl": 0.75, "inner_sp": 200.0}

    snap = {"oven_sub": snapshot_component(outer)}
    assert lookup_logged_signal(snap, "oven_sub/pid controller", "control", "outputs") == 0.75
    assert lookup_logged_signal(snap, "oven_sub/pid controller", "setpoint", "inputs") == 200.0


def test_live_plot_four_mixed_subsystem_signals_stay_in_single_multiaxis_graph(monkeypatch) -> None:
    """Four enabled signals (mix of top-level & sub/child) stay in 1 multiaxis graph ([4])."""
    import matplotlib

    matplotlib.use("Agg")

    class _DummyChild:
        def __init__(self, cid: str, val: float) -> None:
            self.id = cid
            self.inputs = {}
            self.outputs = {"heater_top_duty": val}
            self.parameters = {}

    class _DummySub:
        def __init__(self) -> None:
            self.id = "oven"
            self.inputs = {}
            self.outputs = {
                "Controller Box.heater_middle_duty": 0.25,
                "Controller Box.heater_bottom_duty": 0.50,
                "Controller Box.fan_duty": 0.75,
            }
            self.parameters = {}
            self._cbox = _DummyChild("Controller Box", 0.90)

    cfg = {
        "signals": [
            {"name": "oven_mid", "component": "oven", "port": "Controller Box.heater_middle_duty", "enabled": True},
            {"name": "oven_bot", "component": "oven", "port": "Controller Box.heater_bottom_duty", "enabled": True},
            {"name": "oven_fan", "component": "oven", "port": "Controller Box.fan_duty", "enabled": True},
            {"name": "inner_top", "component": "oven/controller box", "port": "heater_top_duty", "enabled": True},
        ],
        "global_settings": {"layout": "multiaxis", "max_per_graph": 4, "balance_graphs": False},
    }
    sess = LivePlotSession(cfg, t_end=1.0, stream=True, live_mpl=False, interval_s=0.0)
    assert _split_sizes(len(sess.enabled_signals), 4, False) == [4]
    vals = sess._sample_signals(0.5, {"oven": _DummySub()})
    assert vals == {
        "oven_mid": 0.25,
        "oven_bot": 0.50,
        "oven_fan": 0.75,
        "inner_top": 0.90,
    }
