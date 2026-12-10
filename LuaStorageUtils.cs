using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MoonSharp.Interpreter;
using Newtonsoft.Json.Linq;

namespace RoomService;
/// Converts between Lua tables and JSON for RoomService storage
internal static class LuaStorageUtils
{
	/// Deepest table nesting that can be saved
	private const int MaxDepth = 100;

	/// Prefix keeps Lua files apart from the plugin's own storage files
	public static string FileName(string name) => "lua_" + name;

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
				// Only string and number keys can be stored as JSON property names
				string key = p.Key.CastToString();
				if (key == null)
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
					// Number keys were saved as text, give them back as numbers so t[1] still works
					if (IsIntegerKey(p.Name, out long index))
					{
						table[index] = FromJson(script, p.Value);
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
			case JTokenType.Date:
				// Json.NET reads ISO date strings as dates, turn them back into the text that was saved
				return DynValue.NewString(token.Value<DateTime>().ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK", CultureInfo.InvariantCulture));
			default:
				return DynValue.Nil;
		}
	}

	/// True for keys written exactly like an integer ("3", "-2"), not "03" or "3.0"
	private static bool IsIntegerKey(string key, out long value)
	{
		return long.TryParse(key, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value)
			&& value.ToString(CultureInfo.InvariantCulture) == key;
	}
}
