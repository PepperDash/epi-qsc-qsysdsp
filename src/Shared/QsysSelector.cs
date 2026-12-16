using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Crestron.SimplSharp;
using PepperDash.Core;
using PepperDash.Core.Logging;
using PepperDash.Essentials.Core;

namespace PepperDash.Essentials.Plugins.Qsc.Qsys
{
	/// <summary>
	/// A Q-SYS source selector as an Essentials routing device. The named inputs are audio input ports, there is
	/// one output port, and the selected input is the numeric value of a named control. Switching an input port
	/// writes that input's value to the control, and the control's feedback (including changes made on the Q-SYS
	/// side) is mapped back to the current input.
	/// </summary>
	public class QsysSelector : EssentialsDevice, IRoutingMidpointWithFeedback
	{
		/// <summary>
		/// Key of the single output port
		/// </summary>
		public const string OutputPortKey = "output";

		readonly IQsys _parent;
		readonly object _lock = new object();
		readonly Dictionary<int, RoutingInputPort> _inputsByValue = new Dictionary<int, RoutingInputPort>();
		readonly Dictionary<RoutingInputPort, int> _valuesByInput = new Dictionary<RoutingInputPort, int>();
		RoutingInputPort _currentInputPort;
		int? _lastUnknownValue;

		/// <summary>
		/// Named control that holds the selected input number
		/// </summary>
		public string InputTag { get; private set; }

		public RoutingPortCollection<RoutingInputPort> InputPorts { get; private set; }

		public RoutingPortCollection<RoutingOutputPort> OutputPorts { get; private set; }

		public RoutingOutputPort Output { get; private set; }

		public List<RouteSwitchDescriptor> CurrentRoutes { get; } = new List<RouteSwitchDescriptor>();

		public event RouteChangedEventHandler RouteChanged;

		/// <summary>
		/// The input currently selected, or null when the control's value has no matching input (or the DSP is offline)
		/// </summary>
		public RoutingInputPort CurrentInputPort
		{
			get { lock (_lock) { return _currentInputPort; } }
		}

		/// <summary>
		/// Name of the current input, empty for no current input
		/// </summary>
		public StringFeedback CurrentInputNameFeedback { get; private set; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="key">device key</param>
		/// <param name="config">selector block configuration object</param>
		/// <param name="parent">dsp parent instance</param>
		public QsysSelector(string key, QsysSelectorBlockConfig config, IQsys parent)
			: base(key, string.IsNullOrEmpty(config.Label) ? key : config.Label)
		{
			_parent = parent;
			InputTag = config.InputTag;

			InputPorts = new RoutingPortCollection<RoutingInputPort>();
			OutputPorts = new RoutingPortCollection<RoutingOutputPort>();

			Output = new RoutingOutputPort(OutputPortKey, eRoutingSignalType.Audio, eRoutingPortConnectionType.LineAudio,
				OutputPortKey, this);
			OutputPorts.Add(Output);

			CurrentInputNameFeedback = new StringFeedback(key + "-CurrentInputNameFeedback",
				() => CurrentInputPort == null ? string.Empty : CurrentInputPort.Key);

			BuildInputs(config);

			if (config.Disabled)
				return;

			DeviceManager.AddDevice(this);

			parent.CommunicationMonitor.IsOnlineFeedback.OutputChange += (sender, args) =>
			{
				if (!args.BoolValue)
				{
					// Offline: the last value can no longer be trusted
					UpdateCurrentInput(null, null);
					return;
				}

				CrestronInvoke.BeginInvoke(o =>
				{
					if (!string.IsNullOrEmpty(InputTag))
						_parent.GetControl(InputTag);
				});
			};

			this.LogVerbose("Adding Selector '{Key}' InputTag: {InputTag} with {Count} input(s)", Key, InputTag, InputPorts.Count);
		}

		void BuildInputs(QsysSelectorBlockConfig config)
		{
			if (config.Inputs == null)
				return;

			foreach (var input in config.Inputs)
			{
				if (input == null || string.IsNullOrEmpty(input.Name))
				{
					this.LogWarning("Selector {Key} has an input with no name, skipping it", Key);
					continue;
				}

				if (InputPorts.Any(p => p.Key == input.Name))
				{
					this.LogWarning("Selector {Key} has more than one input named {Name}, skipping the repeat", Key, input.Name);
					continue;
				}

				// The selector is the input's value, so a route request carries what gets written to the control
				var port = new RoutingInputPort(input.Name, eRoutingSignalType.Audio, eRoutingPortConnectionType.LineAudio,
					input.Value, this);
				InputPorts.Add(port);
				_valuesByInput[port] = input.Value;

				if (_inputsByValue.ContainsKey(input.Value))
					this.LogWarning("Selector {Key} inputs {First} and {Second} share the value {Value}, feedback reports {First}",
						Key, _inputsByValue[input.Value].Key, input.Name, input.Value);
				else
					_inputsByValue[input.Value] = port;
			}
		}

		/// <summary>
		/// Subscribes to the named control
		/// </summary>
		public void Subscribe()
		{
			if (!string.IsNullOrEmpty(InputTag))
				_parent.SubscribeControl(InputTag);
		}

		/// <summary>
		/// Handles a change of the named control. Call it with the control's numeric value.
		/// </summary>
		/// <param name="customName">named control that changed</param>
		/// <param name="value">numeric value of the control</param>
		public void ParseSubscriptionMessage(string customName, string value)
		{
			if (string.IsNullOrEmpty(InputTag) || !InputTag.Equals(customName, StringComparison.OrdinalIgnoreCase))
				return;

			this.LogDebug("Selector {CustomName} Response: '{Value}'", customName, value);

			double parsed;
			if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed)
				|| double.IsNaN(parsed) || double.IsInfinity(parsed) || Math.Abs(parsed) > int.MaxValue)
			{
				this.LogWarning("Selector {Key} got a value that is not a number: '{Value}'", Key, value);
				UpdateCurrentInput(null, null);
				return;
			}

			var number = (int)Math.Round(parsed);

			RoutingInputPort port;
			bool found;
			lock (_lock)
				found = _inputsByValue.TryGetValue(number, out port);

			if (found)
			{
				UpdateCurrentInput(port, null);
			}
			else
			{
				UpdateCurrentInput(null, number);
			}
		}

		void UpdateCurrentInput(RoutingInputPort port, int? unknownValue)
		{
			bool changed;
			lock (_lock)
			{
				if (unknownValue.HasValue)
				{
					// Log a value with no input once, not on every poll
					if (_lastUnknownValue != unknownValue)
						this.LogWarning("Selector {Key} value {Value} has no matching input", Key, unknownValue.Value);
					_lastUnknownValue = unknownValue;
				}
				else
				{
					_lastUnknownValue = null;
				}

				changed = !ReferenceEquals(_currentInputPort, port);
				_currentInputPort = port;

				CurrentRoutes.Clear();
				if (port != null)
					CurrentRoutes.Add(new RouteSwitchDescriptor(Output, port) { SignalType = eRoutingSignalType.Audio });
			}

			if (!changed)
				return;

			CurrentInputNameFeedback.FireUpdate();

			try
			{
				RouteChanged?.Invoke(this, new RouteSwitchDescriptor(Output, port));
			}
			catch (Exception ex)
			{
				this.LogException(ex, "Error notifying the route change on selector {Key}", Key);
			}
		}

		/// <summary>
		/// Writes the value of the input to the named control
		/// </summary>
		public void ExecuteSwitch(object inputSelector, object outputSelector, eRoutingSignalType signalType)
		{
			try
			{
				if (inputSelector == null)
				{
					this.LogDebug("Selector {Key} has no way to clear a route, ignoring it", Key);
					return;
				}

				var port = FindInput(inputSelector);
				if (port == null)
				{
					this.LogWarning("Unable to find input for selector {Selector} on {Key}", inputSelector, Key);
					return;
				}

				if (string.IsNullOrEmpty(InputTag))
				{
					this.LogWarning("Selector {Key} has no inputTag, unable to switch", Key);
					return;
				}

				int value;
				lock (_lock)
					value = _valuesByInput[port];

				this.LogDebug("Selector {Key} switching to {Input} (value {Value})", Key, port.Key, value);
				_parent.SendControlValue(InputTag, value.ToString(CultureInfo.InvariantCulture));
			}
			catch (Exception ex)
			{
				this.LogException(ex, "Error switching selector {Key}", Key);
			}
		}

		/// <summary>
		/// A selector always has an input, so there is nothing to clear
		/// </summary>
		public void ClearRoute(object outputSelector, eRoutingSignalType signalType)
		{
			this.LogDebug("Selector {Key} has no way to clear a route, ignoring it", Key);
		}

		RoutingInputPort FindInput(object selector)
		{
			var port = selector as RoutingInputPort;
			if (port != null)
				return InputPorts.Contains(port) ? port : null;

			var text = Convert.ToString(selector, CultureInfo.InvariantCulture);

			// A value selector (what the port carries), or the input name
			int number;
			if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out number))
			{
				var byValue = InputPorts.FirstOrDefault(p => _valuesByInput[p] == number);
				if (byValue != null)
					return byValue;
			}

			return InputPorts.FirstOrDefault(p => p.Key.Equals(text, StringComparison.OrdinalIgnoreCase));
		}
	}
}
