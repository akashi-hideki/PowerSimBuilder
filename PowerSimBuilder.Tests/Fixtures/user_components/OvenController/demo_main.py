from __future__ import annotations

import numpy as np
import matplotlib.pyplot as plt

from python_runtime import SimulationData
from python_runtime.components import OvenChamber, PIDController


def main():
    dt = 0.001
    t_end = 5.0
    sim_data = SimulationData(time_step=dt)
    # Component dictionary
    components = {
        "pid controller": PIDController("pid controller"),
        "ovenchamber": OvenChamber("ovenchamber"),
    }

    # PID Controller parameters
    components["pid controller"].parameters["kp"] = 0.01
    components["pid controller"].parameters["ki"] = 0.0001
    components["pid controller"].parameters["kd"] = 0
    components["pid controller"].parameters["out_min"] = 0
    components["pid controller"].parameters["out_max"] = 1
    components["pid controller"].parameters["setpoint"] = 200
    components["pid controller"].parameters["anti_windup"] = False

    # OvenChamber parameters
    components["ovenchamber"].parameters["thermal_resistance"] = 0.5
    components["ovenchamber"].parameters["thermal_capacity"] = 200
    components["ovenchamber"].parameters["ambient_temperature"] = 25
    components["ovenchamber"].parameters["initial_temperature"] = 25
    components["ovenchamber"].parameters["heater_power_max"] = 1000
    components["ovenchamber"].parameters["sensor_offset_top"] = 5
    components["ovenchamber"].parameters["sensor_offset_bottom"] = -5

    # Connection list
    connections = [
        {"from":"pid controller.outputs.control","to":"ovenchamber.inputs.heater_top_duty"},
        {"from":"ovenchamber.outputs.oven_current_temp","to":"pid controller.inputs.measured"},
    ]

    n_steps = int(round(t_end / dt))
    for i in range(n_steps + 1):
        t = i * dt
        for comp in components.values():
            comp.update(t, dt, sim_data)

        for conn in connections:
            src_id, src_sec, src_port = conn["from"].split(".")
            dst_id, dst_sec, dst_port = conn["to"].split(".")
            components[dst_id].inputs[dst_port] = components[src_id].outputs[src_port]

        sim_data.logs.append({
            "time": t,
            "components": {cid: {"inputs": comp.inputs.copy(),
                                 "outputs": comp.outputs.copy(),
                                 "parameters": comp.parameters.copy()}
                           for cid, comp in components.items()}
        })

    # Plot after simulation run
    plot_signals(sim_data, plot_config)
    print("Simulation completed")


# Plot config (base)
# Auto-generated signal config from connections
plot_config = {
    'signals': [
        {'name': 'pid controller_control', 'component': 'pid controller', 'port': 'control', 'enabled': True, 'color': '#FF5733', 'line_style': '-'},
        {'name': 'ovenchamber_oven_current_temp', 'component': 'ovenchamber', 'port': 'oven_current_temp', 'enabled': True, 'color': '#33FF57', 'line_style': '-'},
    ],
    'global_settings': {
        'figure_size': (12, 8),
        'title': 'Simulation Signals',
        'xlabel': 'Time (s)',
        'ylabel': 'Value',
        'grid': True,
        'legend_location': 'upper right',
        'save_format': 'png',
        'dpi': 300
    }
}


# Plot function (code)
def plot_signals(sim_data, plot_config):
    """
    Plot signals based on config

    Parameters:
    sim_data: SimulationData
        Simulation data object
    plot_config: dict
        Plot config
    """

    # Apply global settings
    settings = plot_config['global_settings']
    plt.figure(figsize=settings['figure_size'])
    plt.title(settings['title'])
    plt.xlabel(settings['xlabel'])
    plt.ylabel(settings['ylabel'])

    if settings['grid']:
        plt.grid(True, linestyle='--', alpha=0.7)

    # Filter to valid signals only
    enabled_signals = [s for s in plot_config['signals'] if s['enabled']]

    # Collect and plot data for each signal
    for signal in enabled_signals:
        comp_name = signal['component']
        port_name = signal['port']

        # Lists to store time and values
        times = []
        values = []

        # Collect data at each time step
        for log in sim_data.logs:
            time = log['time']
            comp_data = log['components'].get(comp_name, {})
            outputs = comp_data.get('outputs', {})
            value = outputs.get(port_name, 0)

            times.append(time)
            values.append(value)

        # Plot data
        if times and values:
            color = signal.get('color', None)
            line_style = signal.get('line_style', '-')

            plt.plot(times, values, label=signal['name'], color=color, linestyle=line_style, linewidth=2)

    # Add legend
    plt.legend(loc=settings['legend_location'])

    # Adjust layout
    plt.tight_layout()

    # Save graph
    save_format = settings['save_format']
    dpi = settings['dpi']
    plt.savefig(f'simulation_signals.{save_format}', bbox_inches='tight', dpi=dpi, facecolor='white', edgecolor='white')
    print(f"グラフを 'simulation_signals.{save_format}' に保存しました")

    # Graph display (after savefig)
    plt.show()


def toggle_signal(plot_config, signal_name, enabled=None):
    """
    Toggle signal enabled/disabled

    Parameters:
    plot_config: dict
        Plot config
    signal_name: str
        Signal name
    enabled: bool, optional
        New state (None = toggle)

    Returns:
    bool: new state
    """
    for signal in plot_config['signals']:
        if signal['name'] == signal_name:
            if enabled is None:
                # Toggle
                signal['enabled'] = not signal['enabled']
            else:
                signal['enabled'] = enabled

            status = 'enabled' if signal['enabled'] else 'disabled'
            print(f"信号 '{signal_name}' を {status} に設定しました")
            return signal['enabled']

    print(f"エラー: 信号 '{signal_name}' が見つかりませんでした")
    return False


def list_signals(plot_config):
    """
    List all signals and their states

    Parameters:
    plot_config: dict
        Plot config
    """
    print("Available signals:")
    print("-" * 50)
    for signal in plot_config['signals']:
        status = "enabled" if signal['enabled'] else "disabled"
        print(f"{signal['name']}: {status} (component: {signal['component']}, port: {signal['port']})")


if __name__ == "__main__":
    main()
