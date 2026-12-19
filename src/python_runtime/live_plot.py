"""Real-time live plotting & telemetry streaming for PowerSimBuilder simulations.

Supports two complementary live visualization modes simultaneously:
  - Method A (Matplotlib `plt.ion()`): opens an interactive plot window at t=0 and updates
    decimated lines periodically during `for i in range(n_steps + 1):` when running interactively.
  - Method B (Stdout `PSB_LIVE:` stream): emits compact JSON telemetry packets for C#
    `PythonExecutor.LivePacketReceived` -> `LivePlotMonitorForm` real-time oscilloscope UI.
"""

from __future__ import annotations

import json
import os
import sys
import time
from typing import Any

LIVE_PREFIX = "PSB_LIVE:"


def parse_live_packet(line: str) -> dict[str, Any] | None:
    """Parse a `PSB_LIVE:{...}` telemetry line, returning None for non-live lines."""
    if not line or not line.startswith(LIVE_PREFIX):
        return None
    try:
        data = json.loads(line[len(LIVE_PREFIX) :])
        return data if isinstance(data, dict) else None
    except Exception:
        return None


def _get_dict_ci(mapping: dict[str, Any], key: str) -> Any:
    if key in mapping:
        return mapping[key]
    low = key.lower()
    for k, v in mapping.items():
        if str(k).lower() == low:
            return v
    return None


def _resolve_component_obj(components: dict[str, Any], comp_path: str) -> Any:
    """Resolve top-level (`pid`) or hierarchical subsystem path (`sub/pid`)."""
    if not comp_path or not isinstance(components, dict):
        return None
    if "/" not in comp_path:
        return _get_dict_ci(components, comp_path)
    parts = [p for p in comp_path.split("/") if p]
    if not parts:
        return None
    cur = _get_dict_ci(components, parts[0])
    for part in parts[1:]:
        if cur is None:
            return None
        if isinstance(cur, dict):
            sub = cur.get("_sub")
            cur = _get_dict_ci(sub, part) if isinstance(sub, dict) else _get_dict_ci(cur, part)
            continue
        target_low = part.lower()
        found = None
        for val in vars(cur).values():
            cid = getattr(val, "id", None)
            if cid is not None and str(cid).lower() == target_low:
                found = val
                break
        cur = found
    return cur


def snapshot_component(comp: Any, depth: int = 0) -> dict[str, Any]:
    """Snapshot component inputs/outputs/parameters plus nested subsystem children."""
    entry: dict[str, Any] = {
        "inputs": comp.inputs.copy(),
        "outputs": comp.outputs.copy(),
        "parameters": comp.parameters.copy(),
    }
    if depth < 4:
        sub_map: dict[str, Any] = {}
        try:
            for val in vars(comp).values():
                cid = getattr(val, "id", None)
                if cid is not None and hasattr(val, "inputs") and hasattr(val, "outputs"):
                    sub_map[str(cid).lower()] = snapshot_component(val, depth + 1)
        except Exception:
            pass
        if sub_map:
            entry["_sub"] = sub_map
    return entry


def lookup_logged_signal(
    comp_logs: dict[str, Any],
    comp_path: str,
    port_name: str,
    section_name: str = "outputs",
) -> Any:
    """Lookup a logged signal by top-level (`comp`) or hierarchical (`sub/child`) path."""
    comp_data = _resolve_component_obj(comp_logs, comp_path)
    if not isinstance(comp_data, dict):
        return 0
    port_map = comp_data.get(section_name, comp_data.get("outputs", {}))
    return port_map.get(port_name, 0) if isinstance(port_map, dict) else 0


def _is_truthy_env(name: str, default: bool) -> bool:
    raw = os.environ.get(name, "").strip().lower()
    if not raw:
        return default
    return raw in ("1", "true", "yes", "on")


def should_suppress_final_show() -> bool:
    """Return True when live plotting displays waveforms and final show should skip."""
    return any(
        _is_truthy_env(k, False)
        for k in ("PSB_SUPPRESS_FINAL_SHOW", "PSB_LIVE_STREAM", "PSB_LIVE_PLOT")
    )


def _split_sizes(n: int, per: int = 4, balance: bool = False) -> list[int]:
    """Split n signals into groups of at most `per` (default 4 per graph)."""
    per = max(1, int(per))
    if n <= per:
        return [n]
    if balance:
        k = -(-n // per)
        base, extra = divmod(n, k)
        return [base + (1 if i < extra else 0) for i in range(k)]
    sizes = [per] * (n // per)
    if n % per:
        sizes.append(n % per)
    return sizes


class LivePlotSession:
    """Lightweight throttled live-plot & telemetry session invoked inside simulation loops."""

    def __init__(
        self,
        plot_config: dict[str, Any] | None,
        t_end: float,
        stream: bool | None = None,
        live_mpl: bool | None = None,
        interval_s: float | None = None,
        max_points: int = 1500,
    ) -> None:
        self.plot_config = plot_config or {}
        self.settings = self.plot_config.get("global_settings", {}) or {}
        self.t_end = float(t_end) if t_end and t_end > 0 else 1.0
        self.max_points = max(50, int(max_points))
        self.interval_s = (
            float(interval_s)
            if interval_s is not None
            else float(self.settings.get("live_interval_s", 0.15) or 0.15)
        )

        self.enabled_signals = [
            s
            for s in (self.plot_config.get("signals") or [])
            if isinstance(s, dict) and s.get("enabled", True)
        ]

        if stream is None:
            stream = _is_truthy_env("PSB_LIVE_STREAM", False)
        self.stream_enabled = bool(stream)

        if live_mpl is None:
            backend = os.environ.get("MPLBACKEND", "").strip().lower()
            is_agg = backend == "agg"
            cfg_live = bool(self.settings.get("live_plot", True))
            # Avoid opening a second Matplotlib live window alongside the C# LivePlotMonitorForm
            # unless PSB_LIVE_PLOT=1 is explicitly requested by the user.
            explicit_raw = os.environ.get("PSB_LIVE_PLOT", "").strip()
            if explicit_raw:
                live_mpl = _is_truthy_env("PSB_LIVE_PLOT", False) and (not is_agg)
            else:
                live_mpl = cfg_live and (not is_agg) and (not self.stream_enabled)
        self.live_mpl_enabled = bool(live_mpl)

        self.aborted = False
        self._paused: bool = False
        self._stop_via_button: bool = False
        self._control_file: str | None = os.environ.get("PSB_CONTROL_FILE", "").strip() or None
        self._last_wall: float | None = None
        self._last_t: float = 0.0
        self._last_values: dict[str, float] = {}
        self._pending_t: float = 0.0
        self._pending_components: dict[str, Any] | None = None
        self._times: list[float] = []
        self._series: dict[str, list[float]] = {
            str(s.get("name", f"sig_{idx}")): [] for idx, s in enumerate(self.enabled_signals)
        }
        self._decimate_stride = 1
        self._step_counter = 0

        self._plt: Any = None
        self._fig: Any = None
        self._axes: list[Any] = []
        self._signal_axes: list[tuple[dict[str, Any], Any]] = []
        self._lines: dict[str, Any] = {}
        self._btn_pause: Any = None
        self._btn_stop: Any = None
        self._mpl_cids: list[int] = []
        self._mpl_failed = False

    def _sample_signals(self, t: float, components: dict[str, Any]) -> dict[str, float]:
        vals: dict[str, float] = {}
        for idx, sig in enumerate(self.enabled_signals):
            name = str(sig.get("name", f"sig_{idx}"))
            comp_id = sig.get("component", "")
            port = sig.get("port", "")
            section = str(sig.get("section", "outputs") or "outputs")
            comp = _resolve_component_obj(components, comp_id)
            raw_val: Any = 0.0
            if comp is not None:
                port_map = getattr(comp, section, None)
                if port_map is None and isinstance(comp, dict):
                    port_map = comp.get(section, comp.get("outputs", {}))
                if isinstance(port_map, dict):
                    raw_val = port_map.get(port, 0.0)
            try:
                fval = float(raw_val)
            except (TypeError, ValueError):
                fval = 0.0
            vals[name] = fval
        self._last_values = vals
        self._last_t = float(t)
        return vals

    def _append_decimated(self, t: float, vals: dict[str, float]) -> None:
        self._step_counter += 1
        if self._step_counter % self._decimate_stride != 0 and len(self._times) > 0:
            return
        self._times.append(float(t))
        for name in self._series:
            self._series[name].append(vals.get(name, 0.0))

        # Halve stored points cleanly whenever exceeding 2 * max_points
        if len(self._times) > 2 * self.max_points:
            self._times = self._times[::2]
            for name in self._series:
                self._series[name] = self._series[name][::2]
            self._decimate_stride *= 2

    def _ensure_mpl_window(self) -> bool:
        if self._fig is not None:
            return True
        if self._mpl_failed or not self.enabled_signals:
            return False
        try:
            import matplotlib

            if matplotlib.get_backend().lower() == "agg":
                self._mpl_failed = True
                return False
            import matplotlib.pyplot as plt

            self._plt = plt
            plt.ion()
            n = len(self.enabled_signals)
            layout = str(self.settings.get("layout", "multiaxis") or "multiaxis").lower()
            per = max(1, int(self.settings.get("max_per_graph", 4) or 4))
            balance = bool(self.settings.get("balance_graphs", False))
            if layout == "stacked":
                sizes = [1] * n
            elif layout == "overlay":
                sizes = [n]
            else:
                sizes = _split_sizes(n, per, balance)

            n_graphs = len(sizes)
            width = 17.2
            h = min(max(4.8, n_graphs * 3.8), 9.5)
            fig, hosts = plt.subplots(n_graphs, 1, figsize=(width, h), sharex=True, squeeze=False)
            self._fig = fig
            try:
                self._axes = list(hosts[:, 0])
            except TypeError:
                self._axes = [row[0] if isinstance(row, list | tuple) else row for row in hosts]
            self._signal_axes = []

            biggest = max(sizes)
            if layout != "overlay" and biggest > 1:
                gap = float(self.settings.get("axis_gap", 0.72) or 0.72)
                n_left = (biggest + 1) // 2
                n_right = biggest // 2
                left_in = 0.95 + gap * max(0, n_left - 1)
                right_in = 0.95 + gap * max(0, n_right - 1)
                step = gap / max(1.0, width - left_in - right_in)
                try:
                    fig.subplots_adjust(
                        left=min(0.32, left_in / width),
                        right=max(0.68, 1.0 - right_in / width),
                        top=0.86,
                        bottom=0.14,
                        hspace=0.42,
                    )
                except Exception:
                    pass
            else:
                step = 0.08
                try:
                    fig.subplots_adjust(top=0.86, bottom=0.14)
                except Exception:
                    pass

            tab_colors = [
                "#d62728",
                "#1f77b4",
                "#2ca02c",
                "#9467bd",
                "#ff7f0e",
                "#17becf",
                "#bcbd22",
                "#8c564b",
            ]
            pos = 0
            for host, count in zip(self._axes, sizes, strict=False):
                handles = []
                for j in range(count):
                    sig = self.enabled_signals[pos + j]
                    name = str(sig.get("name", f"sig_{pos + j}"))
                    color = sig.get("color") or tab_colors[(pos + j) % len(tab_colors)]
                    line_style = sig.get("line_style", "-")
                    if layout == "overlay":
                        ax = host
                    else:
                        ax = host if j == 0 else host.twinx()

                    (line,) = ax.plot(
                        [], [], color=color, linestyle=line_style, linewidth=1.6, label=name
                    )
                    handles.append(line)
                    self._lines[name] = line
                    self._signal_axes.append((sig, ax))

                    if layout == "stacked":
                        ax.set_title(name, loc="left", fontsize=9)
                    elif layout != "overlay":
                        side = "left" if j % 2 == 0 else "right"
                        other = "right" if side == "left" else "left"
                        offset = step * (j // 2)
                        try:
                            if j > 0 and hasattr(ax, "patch"):
                                ax.patch.set_visible(False)
                            if hasattr(ax, "yaxis"):
                                ax.yaxis.set_ticks_position(side)
                                ax.yaxis.set_label_position(side)
                            if hasattr(ax, "spines") and side in ax.spines:
                                ax.spines[side].set_visible(True)
                                ax.spines[side].set_position(
                                    ("axes", -offset if side == "left" else 1.0 + offset)
                                )
                                ax.spines[side].set_color(color)
                                if other in ax.spines:
                                    ax.spines[other].set_visible(False)
                                if "top" in ax.spines:
                                    ax.spines["top"].set_visible(False)
                            if hasattr(ax, "tick_params"):
                                ax.tick_params(axis="y", colors=color, labelsize=8)
                            if hasattr(ax, "set_ylabel"):
                                ax.set_ylabel(name, color=color, fontsize=8)
                        except Exception:
                            pass

                    if sig.get("ylim"):
                        ax.set_ylim(*sig["ylim"])

                host.grid(True, linestyle="--", alpha=0.5)
                if layout != "stacked" and handles and hasattr(host, "legend"):
                    try:
                        host.legend(
                            handles,
                            [hnd.get_label() for hnd in handles],
                            loc="lower left",
                            bbox_to_anchor=(0, 1.01),
                            ncol=max(1, min(count, 4)),
                            frameon=False,
                            fontsize=8,
                        )
                    except Exception:
                        pass
                pos += count

            self._axes[-1].set_xlabel(self.settings.get("xlabel", "Time (s)"))
            self._install_mpl_controls(fig)
            plt.show(block=False)
            return True
        except Exception:
            self._mpl_failed = True
            return False

    def _toggle_pause(self, _evt: Any = None) -> None:
        if self.aborted:
            return
        self._paused = not self._paused
        try:
            if self._btn_pause is not None:
                self._btn_pause.label.set_text("Resume" if self._paused else "Pause")
            if self._fig is not None:
                title = self.settings.get("title", "Simulation Signals")
                pct = min(100.0, max(0.0, (self._last_t / self.t_end) * 100.0))
                tag = "Paused" if self._paused else "Live"
                self._fig.suptitle(
                    f"{title} [{tag}: t={self._last_t:.2f} / {self.t_end:g} s ({pct:.1f}%)]"
                )
                if hasattr(self._fig, "canvas"):
                    self._fig.canvas.draw_idle()
        except Exception:
            pass

    def _request_stop(self, _evt: Any = None) -> None:
        self._stop_via_button = True
        self.aborted = True
        self._paused = False

    def _install_mpl_controls(self, fig: Any) -> None:
        self._mpl_cids = []
        canvas = getattr(fig, "canvas", None)
        if canvas is not None and hasattr(canvas, "mpl_connect"):
            try:

                def _on_close(_evt: Any) -> None:
                    self.aborted = True
                    self._paused = False
                    self._stop_via_button = False

                def _on_key(evt: Any) -> None:
                    key = getattr(evt, "key", None)
                    if key == " ":
                        self._toggle_pause()
                    elif key in ("escape", "q"):
                        self._request_stop()

                self._mpl_cids.append(canvas.mpl_connect("close_event", _on_close))
                self._mpl_cids.append(canvas.mpl_connect("key_press_event", _on_key))
            except Exception:
                pass

        if hasattr(fig, "add_axes"):
            try:
                from matplotlib.widgets import Button

                ax_pause = fig.add_axes([0.74, 0.015, 0.10, 0.045])
                ax_stop = fig.add_axes([0.85, 0.015, 0.09, 0.045])
                self._btn_pause = Button(ax_pause, "Pause", color="#eef3fa", hovercolor="#dce7f5")
                self._btn_stop = Button(ax_stop, "Stop", color="#ffecec", hovercolor="#ffd6d6")
                self._btn_pause.on_clicked(self._toggle_pause)
                self._btn_stop.on_clicked(self._request_stop)
            except Exception:
                pass

    def _emit_stream(
        self,
        t: float,
        vals: dict[str, float],
        done: bool = False,
        events: list[dict[str, Any]] | None = None,
    ) -> None:
        pct = min(100.0, max(0.0, (float(t) / self.t_end) * 100.0)) if not done else 100.0
        pkt: dict[str, Any] = {
            "t": round(float(t), 6),
            "t_end": self.t_end,
            "pct": round(pct, 2),
            "done": done,
            "aborted": self.aborted,
            "signals": {k: round(float(v), 6) for k, v in vals.items()},
        }
        if events:
            pkt["events"] = events
        sys.stdout.write(LIVE_PREFIX + json.dumps(pkt, separators=(",", ":")) + "\n")
        sys.stdout.flush()

    def _refresh_mpl(self, t: float) -> None:
        if not self._ensure_mpl_window():
            return
        try:
            plt = self._plt
            if not plt.fignum_exists(self._fig.number):
                self.aborted = True
                return
            for sig, ax in self._signal_axes:
                name = str(sig.get("name", ""))
                line = self._lines.get(name)
                if line is None:
                    continue
                ys = self._series.get(name, [])
                line.set_data(self._times, ys)
                if not sig.get("ylim"):
                    ax.relim()
                    ax.autoscale_view()
                else:
                    ax.relim()
                    ax.autoscale_view(scalex=True, scaley=False)
            pct = min(100.0, max(0.0, (float(t) / self.t_end) * 100.0))
            title = self.settings.get("title", "Simulation Signals")
            self._fig.suptitle(f"{title} [Live: t={t:.2f} / {self.t_end:g} s ({pct:.1f}%)]")
            self._fig.canvas.draw_idle()
            self._fig.canvas.flush_events()
        except Exception:
            self._mpl_failed = True

    def _read_control_state(self) -> str:
        if not self._control_file:
            return "run"
        try:
            with open(self._control_file, encoding="utf-8") as fh:
                cmd = fh.read().strip().lower()
            if cmd in ("pause", "stop", "run"):
                return cmd
        except Exception:
            pass
        return "run"

    def _wait_if_paused(self) -> bool:
        while not self.aborted:
            cmd = self._read_control_state()
            if cmd == "stop":
                self.aborted = True
                self._paused = False
                return False
            if (not self._paused) and (cmd != "pause"):
                return True
            if self.live_mpl_enabled and self._fig is not None and self._plt is not None:
                try:
                    if not self._plt.fignum_exists(self._fig.number):
                        self.aborted = True
                        self._paused = False
                        return False
                    self._fig.canvas.flush_events()
                except Exception:
                    pass
            time.sleep(0.03)
        return False

    def update(self, t: float, components: dict[str, Any], force: bool = False) -> bool:
        """Called per simulation step; throttled to `interval_s` for UI/stdout efficiency."""
        if self.aborted or (not self.stream_enabled and not self.live_mpl_enabled):
            return False

        cmd = self._read_control_state()
        if cmd == "stop":
            self.aborted = True
            return False
        if self._paused or cmd == "pause":
            if not self._wait_if_paused():
                return False
            self._last_wall = None

        self._pending_t = float(t)
        self._pending_components = components
        now = time.monotonic()
        last_wall = self._last_wall
        should_emit = force or last_wall is None or ((now - last_wall) >= self.interval_s)

        if self.live_mpl_enabled:
            vals = self._sample_signals(t, components)
            self._append_decimated(t, vals)
        elif should_emit:
            vals = self._sample_signals(t, components)
        else:
            return False

        if not should_emit:
            return False

        self._last_wall = now
        if self.stream_enabled:
            events: list[dict[str, Any]] = []
            for comp in components.values():
                drain = getattr(comp, "drain_recent_events", None)
                if callable(drain):
                    ev_list = drain()
                    if ev_list:
                        events.extend(ev_list)
            self._emit_stream(t, vals, done=False, events=events or None)
        if self.live_mpl_enabled:
            self._refresh_mpl(t)
        return True

    def finish(self, keep_open: bool = True) -> None:
        """Finalize stream telemetry and close or finalize temporary plt.ion() live window."""
        if (
            not self.aborted
            and self._pending_components is not None
            and (self._last_wall is None or self._pending_t > self._last_t)
        ):
            vals = self._sample_signals(self._pending_t, self._pending_components)
            if self.live_mpl_enabled:
                self._append_decimated(self._pending_t, vals)
                self._refresh_mpl(self._pending_t)
            if self.stream_enabled:
                self._emit_stream(self._pending_t, vals, done=False)
        if self.stream_enabled:
            self._emit_stream(self._last_t, self._last_values, done=True)
        if self._fig is not None and self._plt is not None:
            try:
                is_open = self._plt.fignum_exists(self._fig.number)
                should_keep = (
                    keep_open
                    and is_open
                    and (not self.stream_enabled)
                    and ((not self.aborted) or self._stop_via_button)
                )
                if should_keep:
                    title = self.settings.get("title", "Simulation Signals")
                    state_lbl = (
                        f"Stopped at t={self._last_t:.2f}"
                        if self._stop_via_button
                        else f"Completed: t={self._last_t:.2f}"
                    )
                    if self._stop_via_button:
                        prev_aborted = self.aborted
                        self.aborted = False
                        self._refresh_mpl(self._last_t)
                        self.aborted = prev_aborted
                    else:
                        self._refresh_mpl(self._last_t)
                    self._fig.suptitle(f"{title} [{state_lbl} / {self.t_end:g} s]")
                    try:
                        if self._btn_pause is not None:
                            self._btn_pause.label.set_text("Done")
                        if self._btn_stop is not None:
                            self._btn_stop.label.set_text(
                                "Stopped" if self._stop_via_button else "Ended"
                            )
                    except Exception:
                        pass
                    self._plt.ioff()
                    return
                self._plt.ioff()
                if is_open:
                    self._plt.close(self._fig)
            except Exception:
                pass
            self._fig = None

    def wait(self) -> None:
        """Keep active Method A window open instead of spawning a second final plot."""
        if self._fig is None or self._plt is None or self.stream_enabled:
            return
        if self.aborted and not self._stop_via_button:
            return
        try:
            if self._plt.fignum_exists(self._fig.number):
                self._plt.show(block=True)
        except Exception:
            pass
        finally:
            self._fig = None
