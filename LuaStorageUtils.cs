using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using MoonSharp.Interpreter;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RoomService;
/// Converts between Lua tables and JSON, and reads and writes RoomService's Lua storage files
internal static class LuaStorageUtils
{
	/// Deepest table nesting that can be saved
	private const int MaxDepth = 100;

	/// Same folder ZeepSDK's mod storage uses for RoomService, so existing saves are still found
	internal static string StorageFolder = Path.Combine(
		Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Zeepkist", "Mods", MyPluginInfo.PLUGIN_GUID);

	private static readonly char[] InvalidChars = Path.GetInvalidFileNameChars().Concat(Path.GetInvalidPathChars()).Distinct().ToArray();

	/// Strings stay strings when loading, even if they look like dates,
	/// and anything SaveData accepts can be read back (Json.NET stops at 64 levels by default)
	private static readonly JsonSerializerSettings LoadSettings = new JsonSerializerSettings { DateParseHandling = DateParseHandling.None, MaxDepth = MaxDepth + 1 };

	/// Full path for a Lua save. The lua_ prefix keeps Lua files apart from the plugin's own files,
	/// invalid file name characters are replaced with _ (the same way ZeepSDK does).
	public static string FilePath(string name)
	{
		var sanitized = new string(("lua_" + name).Select(c => InvalidChars.Contains(c) ? '_' : c).ToArray());
		return Path.Combine(StorageFolder, sanitized) + ".json";
	}

	/// Saves a table. Throws if the table can't be saved or the file can't be written.
	/// Writes to a temporary file first, so a failed write never damages the previous save.
	public static void Save(string name, Table data)
	{
		string json = JsonConvert.SerializeObject(ToPlain(data), Formatting.Indented);
		Directory.CreateDirectory(StorageFolder);

		string path = FilePath(name);
		string tempPath = path + ".tmp";
		try
		{
			File.WriteAllText(tempPath, json);
			if (File.Exists(path))
			{
				File.Replace(tempPath, path, null);
			}
			else
			{
				File.Move(tempPath, path);
			}
		}
		finally
		{
			if (File.Exists(tempPath))
			{
				File.Delete(tempPath);
			}
		}
	}

	/// Loads a table, or nil if the file doesn't exist. Throws if the file can't be read or parsed.
	public static DynValue Load(Script script, string name)
	{
		string path = FilePath(name);
		if (!File.Exists(path))
		{
			return DynValue.Nil;
		}
		JToken token = JsonConvert.DeserializeObject<JToken>(File.ReadAllText(path), LoadSettings);
		return FromJson(script, token);
	}

	public static bool Exists(string name) => File.Exists(FilePath(name));

	/// Deletes a save. Returns false if it didn't exist, throws if it couldn't be deleted.
	public static bool Delete(string name)
	{
		string path = FilePath(name);
		if (!File.Exists(path))
		{
			return false;
		}
		File.Delete(path);
		return true;
	}

	/// Lua value -> Dictionary/List/primitive for Json.NET.
	/// Throws InvalidOperationException if a table contains itself or is nested too deep.
	public static object ToPlain(DynValue v)
	{
		return ToPlain(v, new HashSet<Table>(), 0);
	}

	/// Lua table -> Dictionary/List for Json.NET. See ToPlain(DynValue).
	public static object ToPlain(Table t)
	{
		return ToPlain(t, new HashSet<Table>(), 0);
	}

	private static object ToPlain(DynValue v, HashSet<Table> parents, int depth)
	{
		switch (v.Type)
		{
			case DataType.Boolean: return v.Boolean;
			case DataType.Number: return v.Number;
			case DataType.String: return v.String;
			case DataType.Table: return ToPlain(v.Table, parents, depth);
			default: return null; // functions, userdata, nil are not saved
		}
	}

	/// Sequential keys 1..n become a list, anything else a dictionary
	private static object ToPlain(Table t, HashSet<Table> parents, int depth)
	{
		if (depth >= MaxDepth)
		{
			throw new InvalidOperationException($"Table is nested deeper than {MaxDepth} levels");
		}
		if (!parents.Add(t))
		{
			throw new InvalidOperationException("Table contains a reference to itself and can't be saved");
		}

		try
		{
			int n = t.Length;
			if (n > 0 && t.Keys.Count() == n)
			{
				var list = new List<object>();
				for (int i = 1; i <= n; i++)
				{
					list.Add(ToPlain(t.Get(i), parents, depth + 1));
				}
				return list;
			}

			var dict = new Dictionary<string, object>();
			foreach (TablePair p in t.Pairs)
			{
				// String keys are stored as-is, number keys as "[3]" so they load back as numbers.
				// A string key that starts with [ gets one extra [ so it can't be mistaken for a number key.
				// Other key types (booleans, tables, functions) can't be stored and are skipped.
				string key;
				if (p.Key.Type == DataType.String)
				{
					key = p.Key.String.StartsWith("[") ? "[" + p.Key.String : p.Key.String;
				}
				else if (p.Key.Type == DataType.Number)
				{
					key = "[" + NumberKeyText(p.Key.Number) + "]";
				}
				else
				{
					continue;
				}

				dict[key] = ToPlain(p.Value, parents, depth + 1);
			}
			return dict;
		}
		finally
		{
			parents.Remove(t);
		}
	}

	/// JSON -> real Lua values, tables are built in the calling script
	public static DynValue FromJson(Script script, JToken token)
	{
		if (token == null)
		{
			return DynValue.Nil;
		}

		switch (token.Type)
		{
			case JTokenType.Object:
			{
				var table = new Table(script);
				foreach (JProperty p in ((JObject)token).Properties())
				{
					if (p.Name.StartsWith("[["))
					{
						// Escaped string key, see ToPlain
						table[p.Name.Substring(1)] = FromJson(script, p.Value);
					}
					else if (IsNumberKey(p.Name, out double number))
					{
						table[number] = FromJson(script, p.Value);
					}
					else
					{
						table[p.Name] = FromJson(script, p.Value);
					}
				}
				return DynValue.NewTable(table);
			}
			case JTokenType.Array:
			{
				var table = new Table(script);
				int i = 1;
				foreach (JToken item in token)
				{
					table[i++] = FromJson(script, item);
				}
				return DynValue.NewTable(table);
			}
			case JTokenType.Integer:
			case JTokenType.Float:
				return DynValue.NewNumber(token.Value<double>());
			case JTokenType.Boolean:
				return DynValue.NewBoolean(token.Value<bool>());
			case JTokenType.String:
				return DynValue.NewString(token.Value<string>());
			default:
				return DynValue.Nil;
		}
	}

	private static string NumberKeyText(double number) => number.ToString("R", CultureInfo.InvariantCulture);

	/// True for keys saved from a number key, written exactly as "[3]" or "[-1.5]"
	private static bool IsNumberKey(string key, out double number)
	{
		number = 0;
		if (key.Length < 3 || key[0] != '[' || key[key.Length - 1] != ']')
		{
			return false;
		}
		string inner = key.Substring(1, key.Length - 2);
		return double.TryParse(inner, NumberStyles.Float, CultureInfo.InvariantCulture, out number)
			&& NumberKeyText(number) == inner;
	}
}
