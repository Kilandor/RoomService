using System.Collections.Generic;
using System.Linq;
using MoonSharp.Interpreter;
using Newtonsoft.Json.Linq;

namespace RoomService;
/// Converts between Lua tables and JSON for RoomService storage
internal static class LuaStorageUtils
{
    /// Prefix keeps Lua files apart from the plugin's own storage files
    public static string FileName(string name) => "lua_" + name;

    /// Lua value -> Dictionary/List/primitive for Json.NET
    public static object ToPlain(DynValue v)
    {
        switch (v.Type)
        {
            case DataType.Boolean: return v.Boolean;
            case DataType.Number: return v.Number;
            case DataType.String: return v.String;
            case DataType.Table: return ToPlain(v.Table);
            default: return null; // functions, userdata, nil are not saved
        }
    }

    /// Sequential keys 1..n become a list, anything else a dictionary
    public static object ToPlain(Table t)
    {
        int n = t.Length;
        if (n > 0 && t.Keys.Count() == n)
        {
            var list = new List<object>();
            for (int i = 1; i <= n; i++)
            {
                list.Add(ToPlain(t.Get(i)));
            }
            return list;
        }

        var dict = new Dictionary<string, object>();
        foreach (TablePair p in t.Pairs)
        {
            dict[p.Key.CastToString()] = ToPlain(p.Value);
        }
        return dict;
    }

    /// JSON -> real Lua values, tables are built in the calling script
    public static DynValue FromJson(Script script, JToken token)
    {
	    switch (token.Type)
	    {
		    case JTokenType.Object:
		    {
			    var table = new Table(script);
			    foreach (JProperty p in ((JObject)token).Properties())
			    {
				    table[p.Name] = FromJson(script, p.Value);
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
}