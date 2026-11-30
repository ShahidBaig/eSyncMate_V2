using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Collections.Concurrent;

namespace eSyncMate.Processor.Provisioning
{
    /// <summary>
    /// Task 00011 [P3-01]: reads the templates (Provisioning/Templates/*.json next to the application) and merges the
    /// blocks named in "include" (connectors, routes, flows and probes by id; the template's own item wins).
    /// The result is cached per folder; Reload() reads the files again.
    /// </summary>
    public static class TemplateLoader
    {
        public static string DefaultFolder => Path.Combine(AppContext.BaseDirectory, "Provisioning", "Templates");

        private static readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, MarketplaceTemplate>> s_Cache = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>All templates and blocks of a folder, by key, with the includes merged. Load errors are thrown.</summary>
        public static IReadOnlyDictionary<string, MarketplaceTemplate> LoadAll(string? folder = null)
        {
            string l_Folder = Path.GetFullPath(folder ?? DefaultFolder);

            return s_Cache.GetOrAdd(l_Folder, Read);
        }

        public static void Reload(string? folder = null)
        {
            s_Cache.TryRemove(Path.GetFullPath(folder ?? DefaultFolder), out _);
        }

        /// <summary>One template (merged); null when there is no such key.</summary>
        public static MarketplaceTemplate? Get(string key, string? folder = null)
        {
            return LoadAll(folder).TryGetValue(key, out MarketplaceTemplate? l_Template) ? l_Template : null;
        }

        /// <summary>The templates a developer can choose (blocks left out).</summary>
        public static IEnumerable<MarketplaceTemplate> Marketplaces(string? folder = null)
        {
            return LoadAll(folder).Values.Where(t => !t.IsBlock).OrderBy(t => t.DisplayName);
        }

        private static IReadOnlyDictionary<string, MarketplaceTemplate> Read(string folder)
        {
            Dictionary<string, MarketplaceTemplate> l_Raw = new(StringComparer.OrdinalIgnoreCase);

            if (!Directory.Exists(folder))
                return l_Raw;

            foreach (string l_File in Directory.GetFiles(folder, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                MarketplaceTemplate l_Template;

                try
                {
                    l_Template = JsonConvert.DeserializeObject<MarketplaceTemplate>(File.ReadAllText(l_File),
                        new JsonSerializerSettings { MissingMemberHandling = MissingMemberHandling.Error }) ?? throw new InvalidDataException("empty file");
                }
                catch (Exception ex) when (ex is JsonException || ex is InvalidDataException)
                {
                    throw new InvalidDataException($"Template file {Path.GetFileName(l_File)} cannot be read: {ex.Message}", ex);
                }

                l_Template.SourceFile = l_File;

                if (string.IsNullOrWhiteSpace(l_Template.Key))
                    throw new InvalidDataException($"Template file {Path.GetFileName(l_File)} has no \"key\".");

                if (!l_Raw.TryAdd(l_Template.Key, l_Template))
                    throw new InvalidDataException($"Template key \"{l_Template.Key}\" is used by two files: {Path.GetFileName(l_Raw[l_Template.Key].SourceFile)} and {Path.GetFileName(l_File)}.");
            }

            Dictionary<string, MarketplaceTemplate> l_Merged = new(StringComparer.OrdinalIgnoreCase);

            foreach (MarketplaceTemplate l_Template in l_Raw.Values)
                l_Merged[l_Template.Key] = Merge(l_Template, l_Raw, new HashSet<string>(StringComparer.OrdinalIgnoreCase));

            return l_Merged;
        }

        private static MarketplaceTemplate Merge(MarketplaceTemplate template, Dictionary<string, MarketplaceTemplate> all, HashSet<string> path)
        {
            if (!path.Add(template.Key))
                throw new InvalidDataException($"Template \"{template.Key}\" includes itself (through {string.Join(" -> ", path)}).");

            // a deep copy, so the merge never changes the template that was read
            MarketplaceTemplate l_Result = JsonConvert.DeserializeObject<MarketplaceTemplate>(JsonConvert.SerializeObject(template))!;
            l_Result.SourceFile = template.SourceFile;

            foreach (string l_Key in template.Include)
            {
                if (!all.TryGetValue(l_Key, out MarketplaceTemplate? l_Block))
                    throw new InvalidDataException($"Template \"{template.Key}\" includes \"{l_Key}\", which does not exist.");

                MarketplaceTemplate l_Included = Merge(l_Block, all, new HashSet<string>(path, StringComparer.OrdinalIgnoreCase));

                l_Result.Connectors = Combine(l_Included.Connectors, l_Result.Connectors, c => c.Id);
                l_Result.Routes = Combine(l_Included.Routes, l_Result.Routes, r => r.Id);
                l_Result.Flows = Combine(l_Included.Flows, l_Result.Flows, f => f.Id);
                l_Result.Probes = Combine(l_Included.Probes, l_Result.Probes, p => p.Connector + "|" + p.Kind);
                l_Result.Fields = Combine(l_Included.Fields, l_Result.Fields, f => f.Key);

                foreach (var l_Setting in l_Included.CustomerSettings)
                    l_Result.CustomerSettings.TryAdd(l_Setting.Key, l_Setting.Value);
            }

            foreach (string l_Excluded in template.ExcludeRoutes)
            {
                if (l_Result.Routes.RemoveAll(r => r.Id.Equals(l_Excluded, StringComparison.OrdinalIgnoreCase)) == 0)
                    throw new InvalidDataException($"Template \"{template.Key}\": excludeRoutes names route \"{l_Excluded}\", which is not a route of the template or its blocks.");

                if (template.RouteOverrides.Keys.Contains(l_Excluded, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Template \"{template.Key}\": route \"{l_Excluded}\" is both excluded and overridden.");
            }

            if (template.ExcludeRoutes.Count > 0)
            {
                // block connectors that no route uses any more go too (the template's own connectors are kept: the validator reports them)
                HashSet<string> l_Used = new(l_Result.Routes.SelectMany(r => new[] { r.Source.Connector, r.Destination.Connector }).Concat(l_Result.Probes.Select(p => p.Connector)), StringComparer.OrdinalIgnoreCase);
                HashSet<string> l_Own = new(template.Connectors.Select(c => c.Id), StringComparer.OrdinalIgnoreCase);
                l_Result.Connectors.RemoveAll(c => !l_Used.Contains(c.Id) && !l_Own.Contains(c.Id));
            }

            foreach (var l_Override in template.RouteOverrides)
            {
                int l_Index = l_Result.Routes.FindIndex(r => r.Id.Equals(l_Override.Key, StringComparison.OrdinalIgnoreCase));

                if (l_Index < 0)
                    throw new InvalidDataException($"Template \"{template.Key}\": routeOverrides names route \"{l_Override.Key}\", which is not a route of the template or its blocks.");

                JObject l_Route = JObject.FromObject(l_Result.Routes[l_Index]);
                l_Route.Merge(l_Override.Value, new JsonMergeSettings { MergeArrayHandling = MergeArrayHandling.Replace, MergeNullValueHandling = MergeNullValueHandling.Merge });
                l_Result.Routes[l_Index] = l_Route.ToObject<TemplateRoute>(JsonSerializer.Create(new JsonSerializerSettings { MissingMemberHandling = MissingMemberHandling.Error }))!;
            }

            return l_Result;
        }

        // items of the block first, then the template's own; an id defined in both = the template's item
        private static List<T> Combine<T>(List<T> fromBlock, List<T> own, Func<T, string> id)
        {
            HashSet<string> l_Own = new(own.Select(id), StringComparer.OrdinalIgnoreCase);

            return fromBlock.Where(i => !l_Own.Contains(id(i))).Concat(own).ToList();
        }
    }
}
