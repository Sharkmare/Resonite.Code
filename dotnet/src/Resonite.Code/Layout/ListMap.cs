namespace Resonite.Code.Layout;

internal static class ListMap
{
    public static List<T> ListOf<T>(this Dictionary<string, List<T>> map, string key)
    {
        if (!map.TryGetValue(key, out var list))
            map[key] = list = [];
        return list;
    }
}
