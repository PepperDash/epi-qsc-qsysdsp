using System.Collections.Generic;
using Newtonsoft.Json;

namespace PepperDash.Essentials.Plugins.Qsc.Qsys
{
	/// <summary>
	/// QSC Selector Block Configuration. A selector is a numeric Q-SYS named control that picks one of several
	/// inputs. It is registered as an Essentials routing device (named audio inputs, one output) so it can be
	/// placed in a tie-line path.
	/// </summary>
	/// <code>
	/// "selectorBlocks": {
	///		"selector-program": {
	///			"label": "Program Selector",
	///			"inputTag": "RouterOutput1Select",
	///			"inputs": [
	///				{ "name": "Laptop1", "value": 1 },
	///				{ "name": "AppleTv1", "value": 4 }
	///			]
	///		}
	/// }
	/// </code>
	public class QsysSelectorBlockConfig
	{
		/// <summary>
		/// Name shown for the selector
		/// </summary>
		[JsonProperty("label")]
		public string Label { get; set; }

		/// <summary>
		/// Named control that holds the selected input number
		/// </summary>
		[JsonProperty("inputTag")]
		public string InputTag { get; set; }

		[JsonProperty("disabled")]
		public bool Disabled { get; set; }

		/// <summary>
		/// The named inputs. The name becomes the input port key used in tie lines.
		/// </summary>
		[JsonProperty("inputs")]
		public List<QsysSelectorInputConfig> Inputs { get; set; }
	}

	/// <summary>
	/// One named input of a selector
	/// </summary>
	public class QsysSelectorInputConfig
	{
		/// <summary>
		/// Input name, used as the input port key
		/// </summary>
		[JsonProperty("name")]
		public string Name { get; set; }

		/// <summary>
		/// Value written to the named control to select this input
		/// </summary>
		[JsonProperty("value")]
		public int Value { get; set; }
	}
}
