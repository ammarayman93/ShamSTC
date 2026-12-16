#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ISPSystem.Data;
using ISPSystem.DTOs;
using ISPSystem.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ISPSystem.Services
{
    /// <summary>
    /// دائرةُ الأثر: الجوابُ عن «إن انطفأت هذه العلبة، مَن ينطفئ معها؟».
    ///
    /// الرسمُ كلُّهُ مبنيٌّ على مسجَّلٍ لا على مُخمَّن: ضلعُ الأبوةِ من ParentDeviceId،
    /// وضلعُ الوصلةِ من PtpLinks حين يكون اتجاهُها مقروءاً من دورَي طرفيه. وصلةٌ لا يُدرى
    /// أيُّ طرفٍ منها يُغذِّي الآخر تخرجُ من الرسمِ وتُعلَنُ في التحذيرات، لأنَّ إدراجَها
    /// بافتراضٍ يجعلُ الشاشةَ واثقةً ببياناتٍ لا يملكُها أحد.
    ///
    /// السؤالُ سؤالُ بقاءٍ لا سؤالُ مجاورة: بطاقةٌ تسقطُ إن انقطعَ آخرُ طريقٍ حيٍّ يصلُها
    /// برأسِ تغذية، فما بقيَ لهُ طريقٌ ثانٍ نجا ويُذكَرُ ناجياً. وبلا هذا التمييزِ يصبحُ
    /// كلُّ عطلٍ على ظهرِ وصلةٍ احتياطيةٍ كارثةً في التقريرِ لا في الميدان.
    ///
    /// القراءةُ فقط: لا أمرَ هنا يخرجُ إلى جهازٍ ولا حالةً تكتبُها هذه الخدمةُ في القاعدة.
    /// </summary>
    public class RadioBlastRadiusService
    {
        private readonly AppDbContext _context;
        private readonly ILogger<RadioBlastRadiusService> _logger;

        /// <summary>
        /// عمرُ القراءةِ الذي يبقى بعده عددُ العلَب صالحاً للسرد: بعدها يُحفَظُ الرقمُ
        /// في الحسابِ ويوسَمُ في التحذير، لأنَّ عدَّ أمسِ أدقُّ من صفرِ اليوم.
        /// </summary>
        internal const int StaleReadingHours = 24;

        /// <summary>محاكاةٌ بعشراتِ البطاقاتِ قرار؛ بمئاتِها لغوٌ لا يُقرَأُ في شاشة.</summary>
        internal const int MaxSimulatedDevices = 50;

        /// <summary>رؤوسُ التغذيةِ المعروضةُ في صحةِ الرسم: الأضخمُ أولٌ بالعدد.</summary>
        internal const int HeadsShown = 12;

        public RadioBlastRadiusService(AppDbContext context, ILogger<RadioBlastRadiusService> logger)
        {
            _context = context;
            _logger = logger;
        }

        // =========================================================
        // عقدُ الرسمِ الداخلي
        // =========================================================

        /// <summary>ضلعٌ في رسمِ التغذية: من يُغذِّي من، وبأيِّ شاهدٍ حُكمَ بذلك.</summary>
        internal sealed class Edge
        {
            public int From;
            public int To;

            /// <summary>parent | link — شاهدُ الضلعِ لا شكلُه.</summary>
            public string Kind;

            public int? LinkId;
            public string LinkName;

            /// <summary>وصلةٌ محجوزةٌ احتياطاً: تنقذُ صاحبَها عند السؤالِ ولا تُغذِّيهِ الآن.</summary>
            public bool Backup;

            /// <summary>ساقطةٌ بسجلِّ صاحبِها: لا تُعَدُّ طريقَ نجاةٍ ولا سببَ بقاء.</summary>
            public bool Live;
        }

        internal sealed class Node
        {
            public RadioDevice Device;
            public string Tower;
            public string ClientName;
            public readonly List<Edge> In = new();
            public readonly List<Edge> Out = new();
        }

        /// <summary>الرسمُ بعدَ بنائِه: عُقدٌ وأضلاعٌ ومَن يصلُ رأساً ومَن لا يصل.</summary>
        internal sealed class Graph
        {
            public readonly Dictionary<int, Node> Nodes = new();

            /// <summary>بطاقاتٌ لا يُغذِّيها أحدٌ في السجلِّ: رؤوسُ الأشجار، وهي مفترضَةٌ حيّةً.</summary>
            public readonly HashSet<int> Roots = new();

            /// <summary>ما تصلُهُ التغذيةُ من رأسٍ عبرَ أضلاعٍ حيّة.</summary>
            public readonly HashSet<int> Alive = new();

            public readonly List<string> Loops = new();
            public readonly List<string> Warnings = new();

            public int ParentEdges;
            public int LinkEdges;
            public int AmbiguousLinks;
            public int LinksMissingDevice;
            public int DeadLinkEdges;
        }

        /// <summary>حصيلةُ محاكاةٍ على رسمٍ جاهز — البنيةُ التي يقرأُها الجواب.</summary>
        internal sealed class Blast
        {
            public readonly List<RadioImpactNode> Failed = new();
            public readonly List<RadioImpactNode> Direct = new();
            public readonly List<RadioImpactNode> Transitive = new();
            public readonly List<RadioImpactNode> Surviving = new();
            public readonly List<RadioImpactNode> NeedsReview = new();
            public readonly List<RadioImpactNode> Detached = new();
            public readonly List<RadioImpactNode> Unlinked = new();

            public int SubscribersFromCards;
            public int LinkedClientRecords;
            public int NodesWithoutReading;
            public int StaleReadings;
        }

        // =========================================================
        // أسئلةُ الشاشة
        // =========================================================

        /// <summary>سقوطُ بطاقةٍ واحدةٍ وسؤالُها: ما الذي ينطفئُ تحتَها؟</summary>
        public async Task<RadioImpactResponse> ForDeviceAsync(int deviceId, CancellationToken ct)
        {
            var (devices, links, towers, clients) = await LoadAsync(ct);
            if (!devices.Any(d => d.Id == deviceId)) return null;

            var graph = Build(devices, links, towers, clients);
            var blast = Evaluate(graph, new[] { deviceId });
            var response = Compose(graph, blast, deviceId, null, "device");

            var focus = graph.Nodes[deviceId];
            AddUnlinked(response, graph, focus.Device.TowerSiteId);
            return response;
        }

        /// <summary>
        /// سقوطُ برجٍ كلِّه: كلُّ بطاقةٍ على الموقعِ تنطفئُ معَه، لأنَّ السؤالَ هنا عن
        /// الكهرباءِ والوصولِ لا عن علبةٍ بعينِها. ما لا برجَ لهُ لا يدخلُ السؤال.
        /// </summary>
        public async Task<RadioImpactResponse> ForSiteAsync(int siteId, CancellationToken ct)
        {
            var (devices, links, towers, clients) = await LoadAsync(ct);
            var onSite = devices.Where(d => d.TowerSiteId == siteId).ToList();
            if (!towers.ContainsKey(siteId) && onSite.Count == 0) return null;

            var graph = Build(devices, links, towers, clients);
            var blast = Evaluate(graph, onSite.Select(d => d.Id).ToList());
            var response = Compose(graph, blast, null, siteId, "site");

            AddUnlinked(response, graph, siteId);
            if (onSite.Count == 0)
                response.Warnings.Add("لا بطاقةَ راديوَ مسجَّلةً على هذا الموقع: السقوطُ المتخيَّلُ لا أثرَ لهُ في هذا السجلِّ لا في الشبكة.");

            return response;
        }

        /// <summary>
        /// «ماذا لو» ببطاقاتٍ معدودةٍ يسقطُ معاً: المحاكاةُ تُجمِعُ الأثرَ لا تجمعُ الأجوبة،
        /// لأنَّ بطاقةً ينجيها طريقٌ ثانٍ قد لا ينجيها الطريقُ نفسُهُ إن سقطَ هو أيضاً.
        /// </summary>
        public async Task<RadioImpactResponse> SimulateAsync(IReadOnlyList<int> deviceIds, CancellationToken ct)
        {
            var ids = (deviceIds ?? new List<int>()).Distinct().ToList();
            if (ids.Count == 0)
                throw new ArgumentException("اختر بطاقةً واحدةً على الأقلِّ ليُجابَ عن أثرِ سقوطِها.");
            if (ids.Count > MaxSimulatedDevices)
                throw new ArgumentException($"المحاكاةُ تتوقّفُ عند {MaxSimulatedDevices} بطاقة: ما فوقَها سيناريو عامٌّ لا سؤالٌ محدد.");

            var (devices, links, towers, clients) = await LoadAsync(ct);
            var missing = ids.Where(id => devices.All(d => d.Id != id)).ToList();
            var known = ids.Except(missing).ToList();
            if (known.Count == 0) return null;

            var graph = Build(devices, links, towers, clients);
            var blast = Evaluate(graph, known);
            var response = Compose(graph, blast, null, null, "simulate");

            if (missing.Count > 0)
                response.Warnings.Add($"{missing.Count} بطاقةً من الطلبِ لا وجودَ لها في السجلِّ، فأُخرجت من المحاكاةِ لا أُبقيت صِفراً.");

            var sites = devices.Where(d => known.Contains(d.Id) && d.TowerSiteId != null)
                .Select(d => d.TowerSiteId!.Value).Distinct().ToList();
            foreach (var site in sites) AddUnlinked(response, graph, site);

            return response;
        }

        /// <summary>
        /// صحةُ الرسمِ قبلَ الجواب: كم ضلعاً مسجَّلاً وكم وصلةً لا اتجاهَ لها وكم بطاقةً
        /// معلَّقةً بلا أصل. شاشةُ الأثرِ التي لا تعرضُ هذا تبيعُ يقيناً لم تبنِهِ.
        /// </summary>
        public async Task<RadioGraphHealthResponse> HealthAsync(CancellationToken ct)
        {
            var (devices, links, towers, clients) = await LoadAsync(ct);
            var graph = Build(devices, links, towers, clients);

            var isolated = graph.Nodes.Values.Where(n => n.In.Count == 0 && n.Out.Count == 0).ToList();
            var pending = graph.Nodes.Values.Count(n => !Approved(n.Device));

            var heads = graph.Roots.Select(root =>
                {
                    var under = Descendants(graph, new[] { root }).Except(new[] { root })
                        .Select(id => graph.Nodes[id])
                        .Where(n => Approved(n.Device))
                        .ToList();
                    var fromCards = under.Sum(n => n.Device.ConnectedClients ?? 0);
                    var records = under.Count(n => n.Device.ClientId != null);
                    return new RadioGraphHead
                    {
                        DeviceId = root,
                        Name = graph.Nodes[root].Device.Name,
                        Tower = graph.Nodes[root].Tower,
                        Downstream = under.Count,
                        SubscribersFloor = Math.Max(fromCards, records)
                    };
                })
                .OrderByDescending(h => h.Downstream)
                .ThenBy(h => h.Name)
                .Take(HeadsShown)
                .ToList();

            var response = new RadioGraphHealthResponse
            {
                Devices = graph.Nodes.Count,
                ParentEdges = graph.ParentEdges,
                LinkEdges = graph.LinkEdges,
                FeedRoots = graph.Roots.Count,
                Alive = graph.Alive.Count,
                Detached = graph.Nodes.Count - graph.Alive.Count,
                NeedsReview = pending,
                Unlinked = isolated.Count,
                AmbiguousLinks = graph.AmbiguousLinks,
                LinksMissingDevice = graph.LinksMissingDevice,
                Loops = graph.Loops,
                Heads = heads,
                Warnings = graph.Warnings
            };

            if (isolated.Count > 0)
                response.Warnings.Add($"{isolated.Count} بطاقةً بلا أبٍ ولا وصلةٍ مسجَّلة: لا يقطعُ انقطاعُ شيءٍ شيئاً ممّا هنا.");

            return response;
        }

        // =========================================================
        // البناء
        // =========================================================

        private async Task<(List<RadioDevice>, List<PtpLink>, Dictionary<int, string>, Dictionary<int, string>)> LoadAsync(
            CancellationToken ct)
        {
            var devices = await _context.RadioDevices.AsNoTracking()
                .OrderBy(d => d.Name)
                .ToListAsync(ct);

            var links = await _context.PtpLinks.AsNoTracking()
                .Where(l => l.FromDeviceId != null || l.ToDeviceId != null)
                .ToListAsync(ct);

            var siteIds = devices.Where(d => d.TowerSiteId != null).Select(d => d.TowerSiteId!.Value).Distinct().ToList();
            var towers = siteIds.Count == 0
                ? new Dictionary<int, string>()
                : await _context.TowerSites.AsNoTracking()
                    .Where(t => siteIds.Contains(t.Id))
                    .ToDictionaryAsync(t => t.Id, t => t.Name, ct);

            var clientIds = devices.Where(d => d.ClientId != null).Select(d => d.ClientId!.Value).Distinct().ToList();
            var clients = clientIds.Count == 0
                ? new Dictionary<int, string>()
                : await _context.Clients.AsNoTracking()
                    .Where(c => clientIds.Contains(c.Id))
                    .ToDictionaryAsync(c => c.Id, c => c.FullName, ct);

            return (devices, links, towers, clients);
        }

        internal static Graph Build(List<RadioDevice> devices, List<PtpLink> links,
            Dictionary<int, string> towers, Dictionary<int, string> clients)
        {
            var graph = new Graph();

            foreach (var device in devices ?? new List<RadioDevice>())
            {
                if (graph.Nodes.ContainsKey(device.Id)) continue;
                graph.Nodes[device.Id] = new Node
                {
                    Device = device,
                    Tower = device.TowerSiteId != null && towers != null && towers.TryGetValue(device.TowerSiteId.Value, out var name)
                        ? name
                        : null,
                    ClientName = device.ClientId != null && clients != null && clients.TryGetValue(device.ClientId.Value, out var client)
                        ? client
                        : null
                };
            }

            foreach (var device in graph.Nodes.Values.Select(n => n.Device))
            {
                if (device.ParentDeviceId == null) continue;
                if (device.ParentDeviceId.Value == device.Id)
                {
                    graph.Loops.Add($"{device.Name} ← {device.Name} (البطاقةُ تُغذِّي نفسَها)");
                    continue;
                }
                if (!graph.Nodes.ContainsKey(device.ParentDeviceId.Value))
                {
                    graph.Warnings.Add($"«{device.Name}» تشيرُ إلى بطاقةِ تغذيةٍ غيرِ مسجَّلة، فَبقيَ ضربُها معلَّقاً.");
                    continue;
                }

                AddEdge(graph, new Edge
                {
                    From = device.ParentDeviceId.Value,
                    To = device.Id,
                    Kind = "parent",
                    Live = true
                });
                graph.ParentEdges++;
            }

            foreach (var loop in ParentLoops(graph))
                graph.Loops.Add(loop);

            if (links == null)
            {
                Seal(graph);
                return graph;
            }

            foreach (var link in links)
            {
                if (link.FromDeviceId == null || link.ToDeviceId == null)
                {
                    graph.LinksMissingDevice++;
                    continue;
                }
                if (!graph.Nodes.TryGetValue(link.FromDeviceId.Value, out var from) ||
                    !graph.Nodes.TryGetValue(link.ToDeviceId.Value, out var to))
                {
                    graph.LinksMissingDevice++;
                    graph.Warnings.Add($"الوصلةُ «{link.Name}» تحملُ بطاقةً محذوفةً من طرفٍ فيها.");
                    continue;
                }
                if (from.Device.Id == to.Device.Id)
                {
                    graph.Loops.Add($"الوصلةُ «{link.Name}» بين البطاقةِ نفسِها");
                    continue;
                }

                var feeder = Direction(from.Device, to.Device);
                if (feeder == 0)
                {
                    graph.AmbiguousLinks++;
                    continue;
                }

                var up = feeder > 0 ? from : to;
                var down = feeder > 0 ? to : from;
                var live = !string.Equals((link.Status ?? string.Empty).Trim(), "Offline",
                    StringComparison.OrdinalIgnoreCase);

                AddEdge(graph, new Edge
                {
                    From = up.Device.Id,
                    To = down.Device.Id,
                    Kind = "link",
                    LinkId = link.Id,
                    LinkName = link.Name,
                    Backup = link.IsBackup,
                    Live = live
                });
                graph.LinkEdges++;

                if (!live)
                {
                    graph.DeadLinkEdges++;
                    graph.Warnings.Add($"الوصلةُ «{link.Name}» مسجَّلةٌ ساقطة، فلا تُعَدُّ طريقَ تغذيةٍ في الحساب.");
                }
            }

            Seal(graph);
            return graph;
        }

        /// <summary>
        /// ختمُ الرسم: رأسُ التغذيةِ كلُّ بطاقةٍ لا يصلُها ضلعٌ حيّ، وحيٌّ كلُّ ما وصلَهُ رأسٌ
        /// بأضلاعٍ حيّة. بلا هذا الختمِ لا يُعرَفُ الأساس، فيصبحُ كلُّ سؤالٍ عن السقوطِ جوابُهُ
        /// «منقطعةٌ عن الأصل» — وهو وصفُ رسمٍ لم يُبنَ لا وصفُ شبكة.
        /// </summary>
        private static void Seal(Graph graph)
        {
            foreach (var node in graph.Nodes.Values)
            {
                if (node.In.Any(e => e.Live)) continue;
                graph.Roots.Add(node.Device.Id);
            }

            foreach (var id in AliveWithout(graph, Array.Empty<int>()))
                graph.Alive.Add(id);
        }

        private static void AddEdge(Graph graph, Edge edge)
        {
            graph.Nodes[edge.From].Out.Add(edge);
            graph.Nodes[edge.To].In.Add(edge);
        }

        /// <summary>
        /// اتجاهُ الوصلةِ من دورَي طرفيها: مرسلٌ يستقبلُهُ مستقبلٌ لا العكس. صفرٌ يعني أنَّ
        /// السجلَّ لا يقول، وصفرٌ لا يُترجَمُ إلى تخمين.
        /// </summary>
        internal static int Direction(RadioDevice from, RadioDevice to)
        {
            var a = Role(from);
            var b = Role(to);
            if (a == "transmitter" && b == "receiver") return 1;
            if (a == "receiver" && b == "transmitter") return -1;
            return 0;
        }

        private static string Role(RadioDevice device)
            => (device?.Role ?? string.Empty).Trim().ToLowerInvariant();

        internal static bool Approved(RadioDevice device)
            => string.Equals((device?.Lifecycle ?? string.Empty).Trim(), "Approved", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// سلاسلُ الأبوةِ التي تعودُ إلى نفسها. تُجمَعُ بالمرورِ على كلِّ بطاقةٍ مرةً واحدة
        /// معَ مجموعةِ زيارةٍ فلا تلتهمُ حلقةٌ طويلةٌ وقتَ الطلب، وتُسمَّى الحلقةُ واحدةً ولو
        /// مُرِ عليها من أطرافِها كلِّها: ثلاثُ بطاقاتٍ تدورُ حلقةٌ واحدةٌ لا ثلاثُ حلقات.
        /// </summary>
        internal static List<string> ParentLoops(Graph graph)
        {
            var found = new List<string>();
            var reported = new HashSet<string>();

            foreach (var start in graph.Nodes.Keys.OrderBy(id => id).ToArray())
            {
                var path = new List<int>();
                var onPath = new HashSet<int>();
                var cursor = start;

                while (graph.Nodes.TryGetValue(cursor, out var node))
                {
                    path.Add(cursor);
                    onPath.Add(cursor);

                    var parent = node.Device.ParentDeviceId;
                    // التغذيةُ من النفسِ حلقةٌ قالَها البناءُ حرفيّاً فلا تُكرَرُ هنا، والحلقةُ التي
                    // لا تُغلَقُ على مسارِها مجهولةُ الأبِ لا مجهولةِ الدورة.
                    if (parent == null || parent.Value == cursor || !graph.Nodes.ContainsKey(parent.Value)) break;

                    if (onPath.Contains(parent.Value))
                    {
                        var closed = path.IndexOf(parent.Value);
                        var ids = path.Skip(closed).ToList();
                        if (reported.Add(string.Join(",", ids.OrderBy(id => id))))
                            found.Add(string.Join(" ← ", ids.Select(id => graph.Nodes[id].Device.Name))
                                      + " ← " + graph.Nodes[parent.Value].Device.Name);
                        break;
                    }

                    cursor = parent.Value;
                }
            }

            return found;
        }

        // =========================================================
        // المحاكاة
        // =========================================================

        /// <summary>
        /// ما يصلُهُ رأسٌ حيٌّ بعدَ إسقاطِ بطاقات: مرورٌ واسعٌ بمجموعةِ زيارة، وهو الضمانةُ
        /// ألّا تُعيدَ حلقةٌ في السجلِّ الدورةَ إلى ما لا نهاية.
        /// </summary>
        internal static HashSet<int> AliveWithout(Graph graph, IReadOnlyCollection<int> removed)
        {
            var gone = new HashSet<int>(removed ?? Array.Empty<int>());
            var seen = new HashSet<int>();
            var queue = new Queue<int>();

            foreach (var root in graph.Roots)
            {
                if (gone.Contains(root) || !seen.Add(root)) continue;
                queue.Enqueue(root);
            }

            while (queue.Count > 0)
            {
                var id = queue.Dequeue();
                foreach (var edge in graph.Nodes[id].Out)
                {
                    if (!edge.Live || gone.Contains(edge.To) || !seen.Add(edge.To)) continue;
                    queue.Enqueue(edge.To);
                }
            }

            return seen;
        }

        /// <summary>
        /// المسافةُ من البطاقاتِ المسقَطةِ عبرَ أضلاعِ التغذية: أقربُ طريقٍ يُحكَى، لأنَّ
        /// الشاشةَ تسألُ «كم بعيدة» لا «بأيِّ عددٍ من الطرقِ تصلُها».
        /// </summary>
        internal static Dictionary<int, (int Depth, Edge Via)> DepthFrom(Graph graph, IReadOnlyCollection<int> removed)
        {
            var gone = new HashSet<int>(removed ?? Array.Empty<int>());
            var depths = new Dictionary<int, (int Depth, Edge Via)>();
            var queue = new Queue<int>();

            foreach (var id in gone)
            {
                if (!graph.Nodes.ContainsKey(id)) continue;
                queue.Enqueue(id);
                depths[id] = (0, null);
            }

            while (queue.Count > 0)
            {
                var id = queue.Dequeue();
                var here = depths[id].Depth;
                foreach (var edge in graph.Nodes[id].Out)
                {
                    if (edge.Live == false || depths.ContainsKey(edge.To)) continue;
                    depths[edge.To] = (here + 1, edge);
                    queue.Enqueue(edge.To);
                }
            }

            return depths;
        }

        /// <summary>
        /// ما تحتَ بطاقاتٍ معيّنات: مرورٌ واسعٌ في أضلاعِ التغذيةِ النازلة معَ مجموعةِ زيارة،
        /// فالحلقةُ في السجلِّ تُزارةُ مرةً واحدةً ولا تُدارُ أبداً.
        /// </summary>
        internal static HashSet<int> Descendants(Graph graph, IReadOnlyCollection<int> seeds)
        {
            var seen = new HashSet<int>();
            var queue = new Queue<int>();

            foreach (var seed in seeds ?? Array.Empty<int>())
            {
                if (!graph.Nodes.ContainsKey(seed) || !seen.Add(seed)) continue;
                queue.Enqueue(seed);
            }

            while (queue.Count > 0)
            {
                var id = queue.Dequeue();
                foreach (var edge in graph.Nodes[id].Out)
                {
                    if (!edge.Live || !seen.Add(edge.To)) continue;
                    queue.Enqueue(edge.To);
                }
            }

            return seen;
        }

        internal static Blast Evaluate(Graph graph, IReadOnlyCollection<int> removed)
        {
            var gone = new HashSet<int>((removed ?? Array.Empty<int>()).Where(graph.Nodes.ContainsKey));
            var blast = new Blast();

            var after = AliveWithout(graph, gone);
            var depths = DepthFrom(graph, gone);

            var dead = new List<Node>();

            foreach (var id in gone.OrderBy(x => x))
            {
                var node = graph.Nodes[id];
                var row = Row(node, 0, null);
                row.Reason = Approved(node.Device)
                    ? "بطاقةٌ معتمدةٌ في السيناريو"
                    : "بطاقةٌ لم تُعتمد بعد في السيناريو";
                blast.Failed.Add(row);
                if (Approved(node.Device)) dead.Add(node);
            }

            foreach (var pair in depths.OrderBy(p => p.Value.Depth).ThenBy(p => p.Key))
            {
                if (pair.Value.Depth == 0) continue;
                var node = graph.Nodes[pair.Key];
                var edge = pair.Value.Via;

                if (after.Contains(pair.Key))
                {
                    // الطريقُ الذي نجا هو ما يُحكى، لا الطريقُ الذي انقطع: سطرُ النجاةِ يحملُ
                    // ضلعَ البقاءِ باسمِهِ ورقمِهِ، لأنَّ السؤالَ على الشاشة «لماذا بقيت؟» لا «من كان يسقيها؟».
                    var rescue = node.In.FirstOrDefault(e => e.Live && !gone.Contains(e.From) && !e.Backup)
                        ?? node.In.FirstOrDefault(e => e.Live && !gone.Contains(e.From));
                    var spared = Row(node, pair.Value.Depth, rescue);
                    spared.Reason = rescue == null
                        ? "بقيت رأسَ تغذيةٍ لا يسقطُ في هذا السيناريو"
                        : rescue.Backup
                            ? "بقيت تُغذَّى عبرَ وصلةٍ احتياطية"
                            : "بقيت تُغذَّى من طريقٍ آخرَ لم يسقط";
                    blast.Surviving.Add(spared);
                    continue;
                }

                if (!graph.Alive.Contains(pair.Key))
                {
                    var orphan = Row(node, pair.Value.Depth, edge);
                    orphan.Reason = "لم تكن تصلَها تغذيةٌ مثبتةٌ من رأسٍ قبلَ السيناريو";
                    blast.Detached.Add(orphan);
                    continue;
                }

                var row = Row(node, pair.Value.Depth, edge);
                if (!Approved(node.Device))
                {
                    row.Reason = "لم تُعتمد بعد: أثرُها معروفٌ بسجلِها لا بيقينِ وصلِها";
                    blast.NeedsReview.Add(row);
                    continue;
                }

                if (pair.Value.Depth == 1) blast.Direct.Add(row);
                else blast.Transitive.Add(row);
                dead.Add(node);
            }

            Count(blast, dead);
            return blast;
        }

        private static void Count(Blast blast, List<Node> dead)
        {
            var cutoff = DateTime.Now.AddHours(-StaleReadingHours);

            foreach (var node in dead)
            {
                var device = node.Device;
                if (device.ConnectedClients.HasValue)
                {
                    blast.SubscribersFromCards += device.ConnectedClients.Value;
                    if (ReadAt(device) == null || ReadAt(device) < cutoff) blast.StaleReadings++;
                    continue;
                }
                if (device.ClientId != null)
                {
                    blast.LinkedClientRecords++;
                    continue;
                }
                blast.NodesWithoutReading++;
            }
        }

        private static RadioImpactNode Row(Node node, int depth, Edge via)
        {
            var device = node.Device;
            return new RadioImpactNode
            {
                DeviceId = device.Id,
                Name = device.Name,
                Role = device.Role,
                Kind = device.Kind,
                Lifecycle = device.Lifecycle,
                Status = device.Status,
                TowerSiteId = device.TowerSiteId,
                Tower = node.Tower,
                Depth = depth,
                Via = via == null ? null : via.Kind == "parent" ? "بطاقةُ تغذيةٍ مسجَّلة" : "وصلةٌ مسجَّلة",
                ViaLinkId = via?.LinkId,
                ViaLinkName = via?.LinkName,
                ConnectedClients = device.ConnectedClients,
                ClientsReadAt = ReadAt(device),
                LinkedClientName = node.ClientName
            };
        }

        /// <summary>
        /// متى قُرِئَ عددُ العلَب آخرَ مرة: حلقةُ القياسِ أولاً، ثمَّ قراءةُ الإعدادات، ثمَّ
        /// آخرُ ظهور. ثلاثتُها إن غابت تُبقِي السؤالَ بلا جوابٍ بدلَ أن تختَرِعَ تاريخاً.
        /// </summary>
        internal static DateTime? ReadAt(RadioDevice device)
            => device.TelemetryReadAt ?? device.ConfigReadAt ?? device.LastSeenAt;

        // =========================================================
        // الجواب
        // =========================================================

        private static RadioImpactResponse Compose(Graph graph, Blast blast,
            int? deviceId, int? siteId, string scope)
        {
            var response = new RadioImpactResponse
            {
                Scope = scope,
                DeviceId = deviceId,
                DeviceName = deviceId != null && graph.Nodes.TryGetValue(deviceId.Value, out var focus) ? focus.Device.Name : null,
                SiteId = siteId,
                At = DateTime.Now,
                Failed = blast.Failed,
                Direct = blast.Direct,
                Transitive = blast.Transitive,
                Surviving = blast.Surviving,
                NeedsReview = blast.NeedsReview,
                Detached = blast.Detached,
                Loops = graph.Loops,
                Warnings = graph.Warnings,
                FeedRoots = graph.Roots.Count,
                AmbiguousLinks = graph.AmbiguousLinks
            };

            if (siteId != null && graph.Nodes.Values.Any(n => n.Device.TowerSiteId == siteId))
                response.SiteName = graph.Nodes.Values.First(n => n.Device.TowerSiteId == siteId).Tower;

            var down = blast.Failed.Count(n => n.Lifecycle == null || string.Equals(n.Lifecycle.Trim(), "Approved",
                StringComparison.OrdinalIgnoreCase)) + blast.Direct.Count + blast.Transitive.Count;

            response.DevicesDown = down;
            response.PendingReview = blast.NeedsReview.Count;
            response.SubscribersFromCards = blast.SubscribersFromCards;
            response.LinkedClientRecords = blast.LinkedClientRecords;
            response.NodesWithoutReading = blast.NodesWithoutReading;
            response.StaleReadings = blast.StaleReadings;
            response.SubscribersFloor = Math.Max(blast.SubscribersFromCards, blast.LinkedClientRecords);

            if (graph.AmbiguousLinks > 0)
                response.Warnings.Add($"{graph.AmbiguousLinks} وصلةً لا يُدرى أيُّ طرفٍ منها يُغذِّي الآخر: خرجت من الرسمِ فلا تُحصَى ضمنَ المنطفئة.");

            if (blast.SubscribersFromCards > 0 && blast.LinkedClientRecords > 0)
                response.Warnings.Add("بعضُ البطاقاتِ تحتَ بعض: العددُ مأخوذٌ حدّاً أدنى لا مجموعاً، لئلّا يُعَدَّ المشتركُ مرّتين.");

            if (blast.StaleReadings > 0)
                response.Warnings.Add($"{blast.StaleReadings} بطاقةً عددُ علَبِها أقدَمُ من يومٍ: الرقمُ من آخرِ قراءةٍ لا من الآن.");

            if (blast.NodesWithoutReading > 0)
                response.Warnings.Add($"{blast.NodesWithoutReading} بطاقةً لم تُقرأ قطّ: لم تُزَد صِفراً في الحساب، وبقيَ أثرُها مجهولاً معلَناً.");

            if (blast.Surviving.Count > 0)
                response.Warnings.Add($"{blast.Surviving.Count} بطاقةً نجت لأنَّ لها طريقَ تغذيةٍ آخرَ حيًّا.");

            if (response.DevicesDown == 0 && blast.Failed.Count > 0)
                response.Warnings.Add("لا أثرَ مسجَّلاً تحتَ هذه البطاقة: إمّا أنَّهُ رأسٌ لا شيءَ تحته، أو أنَّ وصلاتِهِ لم تُدخَل بعد.");

            return response;
        }

        /// <summary>
        /// البطاقاتُ التي لا يعرفُها الرسم: لا أبَ لها ولا وصلة. تُعرَضُ في موقعِ السؤالِ لا
        /// في الأسطولِ كلِّه، لأنَّ الجوابَ عن «ماذا ينطفئ» لا يحتملُ قائمةَ مَن لا ينطفئ.
        /// </summary>
        private static void AddUnlinked(RadioImpactResponse response, Graph graph, int? siteId)
        {
            if (siteId == null) return;

            foreach (var node in graph.Nodes.Values
                         .Where(n => n.In.Count == 0 && n.Out.Count == 0 && n.Device.TowerSiteId == siteId)
                         .OrderBy(n => n.Device.Name))
            {
                var row = Row(node, 0, null);
                row.Reason = Approved(node.Device)
                    ? "لا أبَ لها ولا وصلةٌ مسجَّلة: لا يقطعُ انقطاعُ هذا الموقعِ شيئاً ممّا يمكنُ إثباتُه"
                    : "لم تُعتمد وهي بلا وصلٍ مسجَّل: السؤالُ عن أثرِها سابقٌ على الجرد";
                response.Unlinked.Add(row);
            }
        }
    }
}
