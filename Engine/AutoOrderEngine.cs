using System;
using System.Collections.Generic;
using System.Linq;
using AutoOrders.Domain;

namespace AutoOrders.Engine
{
    /// <summary>
    /// Silnik generowania zamówień:
    ///  - Promocje -> prosto do wskazanego dostawcy (sztywne ilości).
    ///  - Stable (Nowości/Topka) -> zabezpieczenie w hurtowniach A/B z priorytetem: dostępność -> marża -> cena -> preferencja.
    ///  - Shift Overlaps -> przerzut maksymalnej liczby sztuk ze stałych do wydawców (unit-level) bez utraty pokrycia,
    ///    z bramką minimum logistycznego i z uwzględnieniem stanów sklepów. Dla wydawcy będącego A/B – przerzut LOGICZNY.
    ///  - Backlist -> zamówienia wg cen z API + bramka minimum (po cenach API), ilości po odjęciu stanów i przerzutów;
    ///    gdy supplier to A/B – dokładamy do tego samego koszyka (bez nadpisywania cen hurtowych).
    ///  - Minima A/B -> domknięcie progów; w razie braku możliwości konsolidacja do jednego koszyka.
    /// </summary>
    public sealed class AutoOrderEngine
    {
        private readonly IPriceAvailabilityProvider _pa;   // dostępność/price/marża u dostawców
        private readonly IWholesalerDirectory _wh;         // identyfikacja A/B
        private readonly ITitleProvider _titles;           // tytuł po EAN (do raportu)
        private readonly ITracer _log;                     // log trace
        private readonly IStoreStockProvider _stock;       // stany księgarni (store->ean->qty)
        private readonly ISupplierDirectory _supDir;       // minima logistyczne dostawców

        // ile sztuk STAŁYCH pozostało do zamówienia po odjęciu stanów sklepowych
        private readonly Dictionary<Tuple<int, string>, int> _leftoverStable =
            new Dictionary<Tuple<int, string>, int>(TupleComparer<int, string>.Default);

        // ile sztuk przerzuciliśmy w shifcie: (store, ean, publisher) -> movedQty
        private readonly Dictionary<Tuple<int, string, int>, int> _shiftedToPublisher =
            new Dictionary<Tuple<int, string, int>, int>(TupleComparer<int, string, int>.Default);

        // cache stanów sklepu dla unii EAN-ów (store, ean) -> qty
        private readonly Dictionary<Tuple<int, string>, int> _storeStocks =
            new Dictionary<Tuple<int, string>, int>(TupleComparer<int, string>.Default);

        public AutoOrderEngine(IPriceAvailabilityProvider pa,
                               IWholesalerDirectory wh,
                               ITitleProvider titles,
                               ITracer log,
                               IStoreStockProvider stock,
                               ISupplierDirectory supDir)
        {
            _pa = pa; _wh = wh; _titles = titles; _log = log; _stock = stock; _supDir = supDir;
        }

        // ======= PUNKT WEJŚCIA =======

        public List<SupplierOrder> Generate(
            IEnumerable<PromotionDemand> promos,
            IEnumerable<StableDemand> stable,
            IEnumerable<BacklistDemand> backlist)
        {
            var orders = new List<SupplierOrder>();

            if (promos == null) promos = Enumerable.Empty<PromotionDemand>();
            if (stable == null) stable = Enumerable.Empty<StableDemand>();
            if (backlist == null) backlist = Enumerable.Empty<BacklistDemand>();

            _shiftedToPublisher.Clear();

            // 0) Prefetch stanów (unia stable+backlist) i inicjalizacja braków dla stałych
            var stockIndex = PrefetchStoreStocks(stable, backlist);
            InitLeftover(stable, stockIndex);

            // A) PROMOCJE
            ApplyPromotions(orders, promos);

            // B1) STAŁE → A/B
            RouteStableToWholesalersSimple(orders, stable);

            // B2) SHIFT OVERLAPS → WYDAWCY (z minimum, stanami; dla pub==A/B przerzut LOGICZNY)
            ShiftOverlapsToPublishers(orders, backlist, stable);

            // C) BACKLIST → WYDAWCY (pozostałe ilości po shifcie i po stanie; bramka minimum; dla A/B do tego samego koszyka)
            RouteBacklistExact(orders, backlist, stable);

            // D) MINIMA A/B + ew. konsolidacja
            BalanceWholesalersMinima(orders);

            Cleanup(orders);
            return orders;
        }

        // ======= PREFETCH STANÓW / LEFTOVER =======

        private Dictionary<Tuple<int, string>, int> PrefetchStoreStocks(
            IEnumerable<StableDemand> stable,
            IEnumerable<BacklistDemand> backlist)
        {
            _storeStocks.Clear();

            var byStore = new Dictionary<int, HashSet<string>>();
            Action<int, string> add = (sid, ean) =>
            {
                if (string.IsNullOrWhiteSpace(ean)) return;
                HashSet<string> set;
                if (!byStore.TryGetValue(sid, out set))
                {
                    set = new HashSet<string>(StringComparer.Ordinal);
                    byStore[sid] = set;
                }
                set.Add(ean.Trim());
            };

            foreach (var s in stable) add(s.StoreId, s.Ean);
            foreach (var b in backlist) add(b.StoreId, b.Ean);

            foreach (var kv in byStore)
            {
                var storeId = kv.Key;
                var eans = kv.Value.ToList();
                var dict = _stock.GetMany(storeId, eans);
                if (dict == null) dict = new Dictionary<string, int>(StringComparer.Ordinal);

                for (int i = 0; i < eans.Count; i++)
                {
                    var e = eans[i];
                    int q;
                    _storeStocks[Tuple.Create(storeId, e)] = dict.TryGetValue(e, out q) ? q : 0;
                }
            }

            _log.Info("Stocks prefetch (union stable+backlist): " + _storeStocks.Count + " pozycji (store,ean).");
            return _storeStocks;
        }

        private int GetStoreStock(int storeId, string ean)
        {
            int q;
            return _storeStocks.TryGetValue(Tuple.Create(storeId, ean), out q) ? q : 0;
        }

        private void InitLeftover(IEnumerable<StableDemand> stable,
                                  Dictionary<Tuple<int, string>, int> stockIndex)
        {
            _leftoverStable.Clear();
            foreach (var sd in stable)
            {
                var key = Tuple.Create(sd.StoreId, sd.Ean);
                int current = stockIndex.ContainsKey(key) ? stockIndex[key] : 0;
                int toOrder = Math.Max(0, sd.Qty - current);
                int cur;
                if (!_leftoverStable.TryGetValue(key, out cur)) cur = 0;
                _leftoverStable[key] = cur + toOrder;
            }
        }

        // ======= PROMOCJE =======

        private void ApplyPromotions(List<SupplierOrder> orders, IEnumerable<PromotionDemand> promos)
        {
            foreach (var g in promos.GroupBy(p => p.SupplierId))
            {
                var order = GetOrder(orders, g.Key);
                foreach (var byEan in g.GroupBy(x => x.Ean))
                {
                    var pa = _pa.Get(g.Key, byEan.Key);
                    var price = pa != null ? pa.Price : 0m;
                    var line = GetLine(order, byEan.Key, () => price);
                    foreach (var p in byEan) AddQty(line.QtyPerStore, p.StoreId, p.Qty);
                }
                _log.Info("Promocje: supplier " + g.Key + ", lines=" + order.Lines.Count);
            }
        }

        // ======= STAŁE -> A/B (marża/cena/preferencja) =======

        private void RouteStableToWholesalersSimple(List<SupplierOrder> orders, IEnumerable<StableDemand> stable)
        {
            int A = _wh.GetWholesalerAId();
            int B = _wh.GetWholesalerBId();

            var eans = stable.Select(s => s.Ean).Distinct().ToList();
            var batchA = _pa.GetMany(A, eans);
            var batchB = _pa.GetMany(B, eans);

            PriceAvailability FromBatch(Dictionary<string, PriceAvailability> dict, string ean)
            {
                PriceAvailability pa;
                return dict != null && dict.TryGetValue(ean, out pa) ? pa : null;
            }

            foreach (var sd in stable)
            {
                var key = Tuple.Create(sd.StoreId, sd.Ean);
                int r;
                int remaining = _leftoverStable.TryGetValue(key, out r) ? r : sd.Qty;
                if (remaining <= 0) continue;

                int preferred = sd.Source == StableSource.Nowosci ? A : B;
                int fallback = sd.Source == StableSource.Nowosci ? B : A;

                var paA = FromBatch(batchA, sd.Ean);
                var paB = FromBatch(batchB, sd.Ean);

                int? chosen = ChooseSupplier(preferred, A, paA, B, paB);
                if (!chosen.HasValue)
                {
                    _log.Warn("Stała " + sd.Source + ": " + sd.Ean + " store " + sd.StoreId + " – brak dostępności A/B.");
                    continue;
                }

                var pa = chosen.Value == A ? paA : paB;
                var order = GetOrder(orders, chosen.Value);
                var line = GetLine(order, sd.Ean, () => (pa != null ? pa.Price : 0m));
                AddQty(line.QtyPerStore, sd.StoreId, remaining);
            }
        }

        private int? ChooseSupplier(int preferredId, int idA, PriceAvailability paA, int idB, PriceAvailability paB)
        {
            bool availA = paA != null && paA.IsAvailable;
            bool availB = paB != null && paB.IsAvailable;

            if (availA && !availB) return idA;
            if (!availA && availB) return idB;
            if (!availA && !availB) return null;

            var mA = paA != null ? paA.MarginPct : 0m;
            var mB = paB != null ? paB.MarginPct : 0m;
            if (mA != mB) return mA > mB ? idA : idB;

            var cA = paA != null ? paA.Price : decimal.MaxValue;
            var cB = paB != null ? paB.Price : decimal.MaxValue;
            if (cA != cB) return cA < cB ? idA : idB;

            return preferredId;
        }

        private bool IsWholesaler(int supplierId)
        {
            return supplierId == _wh.GetWholesalerAId() || supplierId == _wh.GetWholesalerBId();
        }

        // ======= SHIFT OVERLAPS -> WYDAWCY (unit-level, ceny z API) + MINIMUM + STANY + LOGICZNY SHIFT dla A/B =======

        private void ShiftOverlapsToPublishers(List<SupplierOrder> orders,
                                               IEnumerable<BacklistDemand> backlist,
                                               IEnumerable<StableDemand> stable)
        {
            if (backlist == null) return;

            // (store,ean) -> publisherId (tylko overlapy)
            var stableOverlap = stable
                .Where(sd => sd.IsOverlapWithBacklist && sd.BacklistSupplierId.HasValue)
                .GroupBy(sd => Tuple.Create(sd.StoreId, sd.Ean), TupleComparer<int, string>.Default)
                .ToDictionary(g => g.Key, g => g.First().BacklistSupplierId.Value, TupleComparer<int, string>.Default);

            // Backlist per (store, ean, publisher) + API price
            var blTriples = backlist
                .GroupBy(b => Tuple.Create(b.StoreId, b.Ean, b.SupplierId), TupleComparer<int, string, int>.Default)
                .Select(g =>
                {
                    decimal? apiPrice = null;
                    foreach (var x in g)
                    {
                        if (x.ApiUnitPrice.HasValue) { apiPrice = x.ApiUnitPrice; break; }
                    }
                    return new
                    {
                        StoreId = g.Key.Item1,
                        Ean = g.Key.Item2,
                        PublisherId = g.Key.Item3,
                        Qty = g.Sum(x => x.Qty),
                        ApiUnitPrice = apiPrice
                    };
                })
                .ToList();

            if (blTriples.Count == 0) return;

            int A = _wh.GetWholesalerAId();
            int B = _wh.GetWholesalerBId();

            var orderA = orders.FirstOrDefault(o => o.SupplierId == A);
            var orderB = orders.FirstOrDefault(o => o.SupplierId == B);

            // fallback PA dla wydawców (gdy brak ceny w API)
            var allEans = blTriples.Select(t => t.Ean).Distinct().ToList();
            var publisherIds = blTriples.Select(t => t.PublisherId).Distinct().ToList();
            var paByPublisher = new Dictionary<int, Dictionary<string, PriceAvailability>>();
            foreach (var pubId in publisherIds) paByPublisher[pubId] = _pa.GetMany(pubId, allEans);

            // ===== helpers =====
            int QtyInAB(int storeId, string ean)
            {
                int sum = 0;
                if (orderA != null)
                {
                    var la = orderA.Lines.FirstOrDefault(l => l.Ean == ean);
                    int qa;
                    if (la != null && la.QtyPerStore.TryGetValue(storeId, out qa)) sum += qa;
                }
                if (orderB != null)
                {
                    var lb = orderB.Lines.FirstOrDefault(l => l.Ean == ean);
                    int qb;
                    if (lb != null && lb.QtyPerStore.TryGetValue(storeId, out qb)) sum += qb;
                }
                return sum;
            }

            decimal UnitPriceForPublisher(int pubId, string ean, decimal? apiPrice)
            {
                if (apiPrice.HasValue && apiPrice.Value > 0m) return apiPrice.Value;
                Dictionary<string, PriceAvailability> d;
                PriceAvailability pa;
                if (paByPublisher.TryGetValue(pubId, out d) && d != null &&
                    d.TryGetValue(ean, out pa) && pa != null && pa.Price > 0m)
                    return pa.Price;
                return 0m;
            }

            int TakeFromWholesalers(int storeId, string ean, int need)
            {
                if (need <= 0) return 0;

                var candidates = new List<Tuple<SupplierOrder, SupplierOrderLine, int, decimal, decimal>>();

                Action<SupplierOrder, int> addCandidate = (ord, supplierId) =>
                {
                    if (ord == null) return;
                    var ln = ord.Lines.FirstOrDefault(x => x.Ean == ean);
                    if (ln == null) return;

                    int q;
                    if (!ln.QtyPerStore.TryGetValue(storeId, out q) || q <= 0) return;

                    var paMap = _pa.GetMany(supplierId, new[] { ean });
                    decimal margin = 0m, price = ln.UnitPrice;
                    PriceAvailability pa;
                    if (paMap != null && paMap.TryGetValue(ean, out pa) && pa != null)
                    {
                        margin = pa.MarginPct;
                        if (pa.Price > 0m) price = pa.Price;
                    }
                    candidates.Add(Tuple.Create(ord, ln, q, margin, price));
                };

                addCandidate(orderA, A);
                addCandidate(orderB, B);

                candidates = candidates
                    .OrderBy(c => c.Item4)               // rosnąco po marży (gorsza najpierw)
                    .ThenByDescending(c => c.Item5)      // malejąco po cenie
                    .ToList();

                int taken = 0;
                for (int i = 0; i < candidates.Count && need > 0; i++)
                {
                    var c = candidates[i];
                    int move = Math.Min(need, c.Item3);

                    int cur;
                    if (!c.Item2.QtyPerStore.TryGetValue(storeId, out cur)) cur = 0;
                    c.Item2.QtyPerStore[storeId] = cur - move;

                    if (c.Item2.QtyPerStore.Values.Sum() <= 0)
                        c.Item1.Lines.Remove(c.Item2);

                    taken += move;
                    need -= move;
                }
                return taken;
            }

            // ===== logika minimum + wartości liczone na EFEKTYWNYCH ilościach (po stanie) =====

            var plannedValueByPublisher = new Dictionary<int, decimal>();
            foreach (var pubId in publisherIds)
            {
                decimal sum = 0m;
                foreach (var t in blTriples.Where(x => x.PublisherId == pubId))
                {
                    int eff = Math.Max(0, t.Qty - GetStoreStock(t.StoreId, t.Ean));
                    if (eff <= 0) continue;
                    var up = UnitPriceForPublisher(pubId, t.Ean, t.ApiUnitPrice);
                    if (up > 0m) sum += up * eff;
                }
                plannedValueByPublisher[pubId] = sum;
            }

            var existingValueByPublisher = new Dictionary<int, decimal>();
            foreach (var pubId in publisherIds)
            {
                decimal sum = 0m;
                var orderPub = orders.FirstOrDefault(o => o.SupplierId == pubId);
                if (orderPub != null)
                {
                    foreach (var l in orderPub.Lines)
                    {
                        int totalQty = 0;
                        foreach (var v in l.QtyPerStore.Values) totalQty += v;
                        sum += l.UnitPrice * totalQty;
                    }
                }
                existingValueByPublisher[pubId] = sum;
            }

            var potentialShiftByPublisher = new Dictionary<int, decimal>();
            foreach (var pubId in publisherIds)
            {
                decimal sum = 0m;
                foreach (var t in blTriples.Where(x => x.PublisherId == pubId))
                {
                    var keySE = Tuple.Create(t.StoreId, t.Ean);
                    int pubFromStable;
                    if (!stableOverlap.TryGetValue(keySE, out pubFromStable) || pubFromStable != pubId) continue;

                    int inAB = QtyInAB(t.StoreId, t.Ean);
                    if (inAB <= 0) continue;

                    int eff = Math.Max(0, t.Qty - GetStoreStock(t.StoreId, t.Ean));
                    if (eff <= 0) continue;

                    int maxMoveUnits = Math.Min(eff, inAB);
                    var up = UnitPriceForPublisher(pubId, t.Ean, t.ApiUnitPrice);
                    if (up > 0m) sum += up * maxMoveUnits;
                }
                potentialShiftByPublisher[pubId] = sum;
            }

            var minByPublisher = new Dictionary<int, decimal>();
            foreach (var id in publisherIds) minByPublisher[id] = _supDir.GetMinOrderValue(id);

            var allowShiftPublisher = new HashSet<int>();
            foreach (var pubId in publisherIds)
            {
                var baseVal = existingValueByPublisher[pubId] + plannedValueByPublisher[pubId];
                var possible = baseVal + potentialShiftByPublisher[pubId];
                var minVal = minByPublisher[pubId];

                if (minVal <= 0m || possible >= minVal)
                    allowShiftPublisher.Add(pubId);
                else
                    _log.Warn("Backlist shift: publisher " + pubId + " pominięty – nawet maksymalny przerzut nie domknie minimum (" +
                              possible.ToString("0.00") + " < " + minVal.ToString("0.00") + ").");
            }

            // 1) domykanie deficytu
            foreach (var pubId in publisherIds)
            {
                if (!allowShiftPublisher.Contains(pubId)) continue;

                decimal minVal = minByPublisher[pubId];
                decimal currentVal = existingValueByPublisher[pubId] + plannedValueByPublisher[pubId];

                foreach (var t in blTriples.Where(x => x.PublisherId == pubId))
                {
                    var keySE = Tuple.Create(t.StoreId, t.Ean);
                    int pubFromStable;
                    if (!stableOverlap.TryGetValue(keySE, out pubFromStable) || pubFromStable != pubId) continue;

                    int inAB = QtyInAB(t.StoreId, t.Ean);
                    if (inAB <= 0) continue;

                    int effQtyBacklist = Math.Max(0, t.Qty - GetStoreStock(t.StoreId, t.Ean));
                    int maxMoveUnits = Math.Min(effQtyBacklist, inAB);
                    if (maxMoveUnits <= 0) continue;

                    var unitPricePub = UnitPriceForPublisher(pubId, t.Ean, t.ApiUnitPrice);
                    if (unitPricePub <= 0m) continue;

                    // gdy pub == A/B -> przerzut LOGICZNY (tylko tag, bez zdejmowania z koszyków)
                    if (IsWholesaler(pubId))
                    {
                        int takenLogical = maxMoveUnits; // ile „zaliczamy” do minimum
                        if (takenLogical > 0)
                        {
                            var movedKey = Tuple.Create(t.StoreId, t.Ean, pubId);
                            int movedSoFar;
                            if (!_shiftedToPublisher.TryGetValue(movedKey, out movedSoFar)) movedSoFar = 0;
                            _shiftedToPublisher[movedKey] = movedSoFar + takenLogical;

                            currentVal += unitPricePub * takenLogical;
                            _log.Info("Backlist shift (min, logical A/B): store=" + t.StoreId + " ean=" + t.Ean +
                                      " pub=" + pubId + " tagged=" + takenLogical + "/" + maxMoveUnits +
                                      " @ " + unitPricePub.ToString("0.00") + "; now=" + currentVal.ToString("0.00"));
                        }
                        continue;
                    }

                    // normalny przerzut fizyczny
                    int needUnits = 0;
                    if (currentVal < minVal)
                    {
                        var deficit = minVal - currentVal;
                        needUnits = (int)Math.Ceiling(deficit / unitPricePub);
                        if (needUnits < 0) needUnits = 0;
                    }

                    int capToMove = (needUnits > 0) ? Math.Min(maxMoveUnits, needUnits) : 0;
                    if (capToMove > 0)
                    {
                        int taken = TakeFromWholesalers(t.StoreId, t.Ean, capToMove);
                        if (taken > 0)
                        {
                            var orderPub = GetOrder(orders, pubId);
                            var linePub = GetLine(orderPub, t.Ean, delegate { return unitPricePub; });
                            if (linePub.UnitPrice <= 0m && unitPricePub > 0m) linePub.UnitPrice = unitPricePub;
                            AddQty(linePub.QtyPerStore, t.StoreId, taken);

                            var movedKey = Tuple.Create(t.StoreId, t.Ean, pubId);
                            int movedSoFar;
                            if (!_shiftedToPublisher.TryGetValue(movedKey, out movedSoFar)) movedSoFar = 0;
                            _shiftedToPublisher[movedKey] = movedSoFar + taken;

                            currentVal += unitPricePub * taken;
                            _log.Info("Backlist shift (min, physical): store=" + t.StoreId + " ean=" + t.Ean +
                                      " pub=" + pubId + " moved=" + taken + "/" + capToMove +
                                      " @ " + unitPricePub.ToString("0.00") + "; now=" + currentVal.ToString("0.00"));
                        }
                    }
                }
            }

            // 2) ekstra przerzut („maksymalnie dużo”)
            foreach (var pubId in publisherIds)
            {
                if (!allowShiftPublisher.Contains(pubId)) continue;

                foreach (var t in blTriples.Where(x => x.PublisherId == pubId))
                {
                    var keySE = Tuple.Create(t.StoreId, t.Ean);
                    int pubFromStable;
                    if (!stableOverlap.TryGetValue(keySE, out pubFromStable) || pubFromStable != pubId) continue;

                    int inAB = QtyInAB(t.StoreId, t.Ean);
                    if (inAB <= 0) continue;

                    int effQtyBacklist = Math.Max(0, t.Qty - GetStoreStock(t.StoreId, t.Ean));
                    int maxMoveUnits = Math.Min(effQtyBacklist, inAB);
                    if (maxMoveUnits <= 0) continue;

                    var unitPricePub = UnitPriceForPublisher(pubId, t.Ean, t.ApiUnitPrice);
                    if (unitPricePub <= 0m) continue;

                    if (IsWholesaler(pubId))
                    {
                        int tagged = maxMoveUnits;
                        if (tagged > 0)
                        {
                            var movedKey = Tuple.Create(t.StoreId, t.Ean, pubId);
                            int movedSoFar;
                            if (!_shiftedToPublisher.TryGetValue(movedKey, out movedSoFar)) movedSoFar = 0;
                            _shiftedToPublisher[movedKey] = movedSoFar + tagged;

                            _log.Info("Backlist shift (extra, logical A/B): store=" + t.StoreId + " ean=" + t.Ean +
                                      " pub=" + pubId + " tagged=" + tagged + "/" + maxMoveUnits +
                                      " @ " + unitPricePub.ToString("0.00"));
                        }
                        continue;
                    }

                    int taken = TakeFromWholesalers(t.StoreId, t.Ean, maxMoveUnits);
                    if (taken > 0)
                    {
                        var orderPub = GetOrder(orders, pubId);
                        var linePub = GetLine(orderPub, t.Ean, delegate { return unitPricePub; });
                        if (linePub.UnitPrice <= 0m && unitPricePub > 0m) linePub.UnitPrice = unitPricePub;
                        AddQty(linePub.QtyPerStore, t.StoreId, taken);

                        var movedKey = Tuple.Create(t.StoreId, t.Ean, pubId);
                        int movedSoFar;
                        if (!_shiftedToPublisher.TryGetValue(movedKey, out movedSoFar)) movedSoFar = 0;
                        _shiftedToPublisher[movedKey] = movedSoFar + taken;

                        _log.Info("Backlist shift (extra, physical): store=" + t.StoreId + " ean=" + t.Ean +
                                  " pub=" + pubId + " moved=" + taken + "/" + maxMoveUnits +
                                  " @ " + unitPricePub.ToString("0.00"));
                    }
                }
            }

            // Sprzątanie pustych linii po zdjęciu sztuk z A/B
            foreach (var o in orders)
                o.Lines.RemoveAll(l => l.QtyPerStore.Values.Sum() <= 0);
        }

        // ======= BACKLIST -> WYDAWCY (wartość/ceny z API) + MINIMUM + STANY + ROLLBACK + A/B w tym samym koszyku =======

        private void RouteBacklistExact(List<SupplierOrder> orders,
                                        IEnumerable<BacklistDemand> backlist,
                                        IEnumerable<StableDemand> stable)
        {
            if (backlist == null) return;

            var stableIndex = stable
                .GroupBy(sd => Tuple.Create(sd.StoreId, sd.Ean), TupleComparer<int, string>.Default)
                .ToDictionary(g => g.Key, g => g.First(), TupleComparer<int, string>.Default);

            foreach (var grp in backlist.GroupBy(b => b.SupplierId))
            {
                int supplierId = grp.Key;

                // ile już przerzucono w shifcie dla tego wydawcy
                var movedForThisPublisher = new Dictionary<Tuple<int, string>, int>(TupleComparer<int, string>.Default);
                var shiftedTriples = new Dictionary<Tuple<int, string, int>, int>(TupleComparer<int, string, int>.Default);
                foreach (var kv in _shiftedToPublisher)
                {
                    if (kv.Key.Item3 != supplierId) continue;
                    shiftedTriples[kv.Key] = kv.Value;
                    var keySE = Tuple.Create(kv.Key.Item1, kv.Key.Item2);
                    int cur;
                    if (!movedForThisPublisher.TryGetValue(keySE, out cur)) cur = 0;
                    movedForThisPublisher[keySE] = cur + kv.Value;
                }

                // wartość remaining + moved (po stanach)
                var qtyPerEan = grp.GroupBy(b => b.Ean)
                                   .ToDictionary(g => g.Key, g => g.Sum(x => x.Qty), StringComparer.Ordinal);

                decimal remainingValue = 0m;
                decimal movedValue = 0m;

                foreach (var e in qtyPerEan.Keys)
                {
                    // cena jednostkowa (API/fallback PA)
                    decimal unitPriceApi = 0m;
                    var apiPriceNullable = grp.Where(x => x.Ean == e).Select(x => x.ApiUnitPrice).FirstOrDefault(p => p.HasValue);
                    if (apiPriceNullable.HasValue) unitPriceApi = apiPriceNullable.Value;
                    else
                    {
                        var paDict0 = _pa.GetMany(supplierId, new[] { e });
                        PriceAvailability paTmp0;
                        if (paDict0 != null && paDict0.TryGetValue(e, out paTmp0) && paTmp0 != null)
                            unitPriceApi = paTmp0.Price;
                    }
                    if (unitPriceApi < 0m) unitPriceApi = 0m;

                    int remainQtyTotal = grp.Where(x => x.Ean == e)
                        .Sum(x =>
                        {
                            var keySE = Tuple.Create(x.StoreId, x.Ean);
                            int moved = movedForThisPublisher.ContainsKey(keySE) ? movedForThisPublisher[keySE] : 0;
                            int storeStock = GetStoreStock(x.StoreId, x.Ean);
                            int eff = x.Qty - storeStock - moved;
                            return eff > 0 ? eff : 0;
                        });
                    if (remainQtyTotal > 0) remainingValue += unitPriceApi * remainQtyTotal;

                    int movedQtyTotal = shiftedTriples.Where(k => k.Key.Item3 == supplierId && k.Key.Item2 == e)
                                                      .Sum(k => k.Value);
                    if (movedQtyTotal > 0) movedValue += unitPriceApi * movedQtyTotal;
                }

                decimal totalPlanned = movedValue + remainingValue;
                decimal minValue = _supDir.GetMinOrderValue(supplierId);

                if (!IsWholesaler(supplierId) && minValue > 0m && totalPlanned < minValue)
                {
                    _log.Warn($"Backlist: publisher {supplierId} – łączna wartość {totalPlanned:0.00} < min {minValue:0.00}. Cofam przerzuty.");
                    RollbackShiftsForPublisher(orders, supplierId, shiftedTriples);
                    foreach (var key in shiftedTriples.Keys.ToList())
                        _shiftedToPublisher.Remove(key);
                    continue;
                }

                // budujemy zamówienie u wydawcy – tylko pozostałe sztuki po shifcie i po stanie
                var order = GetOrder(orders, supplierId);

                foreach (var b in grp)
                {
                    var keySE = Tuple.Create(b.StoreId, b.Ean);
                    int moved = movedForThisPublisher.ContainsKey(keySE) ? movedForThisPublisher[keySE] : 0;
                    int storeStock = GetStoreStock(b.StoreId, b.Ean);
                    int remaining = b.Qty - storeStock - moved;
                    if (remaining <= 0) continue;

                    // unitPrice z API (fallback PA) – DO WYLICZEŃ; dla A/B nie nadpisujemy cen linii
                    decimal unitPriceApi = b.ApiUnitPrice.HasValue ? b.ApiUnitPrice.Value : 0m;
                    if (unitPriceApi <= 0m)
                    {
                        var paDict = _pa.GetMany(supplierId, new[] { b.Ean });
                        PriceAvailability pa0;
                        if (paDict != null && paDict.TryGetValue(b.Ean, out pa0) && pa0 != null)
                            unitPriceApi = pa0.Price;
                    }

                    var line = order.Lines.FirstOrDefault(x => x.Ean == b.Ean);
                    if (line == null)
                    {
                        decimal priceFactory = unitPriceApi;
                        if (IsWholesaler(supplierId))
                        {
                            var paDict = _pa.GetMany(supplierId, new[] { b.Ean });
                            PriceAvailability paW;
                            if (paDict != null && paDict.TryGetValue(b.Ean, out paW) && paW != null && paW.Price > 0m)
                                priceFactory = paW.Price;
                        }
                        line = new SupplierOrderLine { Ean = b.Ean, Title = _titles.GetTitle(b.Ean), UnitPrice = priceFactory };
                        order.Lines.Add(line);
                    }
                    else
                    {
                        if (!IsWholesaler(supplierId) && line.UnitPrice <= 0m && unitPriceApi > 0m)
                            line.UnitPrice = unitPriceApi;
                    }

                    AddQty(line.QtyPerStore, b.StoreId, remaining);

                    // overlapy – zdejmij leftover stałych o tyle, ile faktycznie trafiło teraz
                    var keyLeft = Tuple.Create(b.StoreId, b.Ean);
                    int left;
                    StableDemand sdCandidate;
                    if (stableIndex.TryGetValue(keyLeft, out sdCandidate)
                        && sdCandidate.IsOverlapWithBacklist
                        && sdCandidate.BacklistSupplierId == supplierId
                        && _leftoverStable.TryGetValue(keyLeft, out left) && left > 0)
                    {
                        var take = Math.Min(left, remaining);
                        _leftoverStable[keyLeft] = left - take;
                    }
                }

                _log.Info("Backlist: supplier " + supplierId + " – przyjęto (łącznie " +
                          totalPlanned.ToString("0.00") + " ≥ min " + minValue.ToString("0.00") +
                          "); ceny z API; tylko pozostałe sztuki po shifcie i stanie.");
            }
        }

        // Cofnięcie przerzutów do A/B, gdy minimum wydawcy nie do domknięcia
        private void RollbackShiftsForPublisher(List<SupplierOrder> orders, int publisherId, Dictionary<Tuple<int, string, int>, int> shifted)
        {
            if (shifted == null || shifted.Count == 0) return;

            // dla A/B przerzuty były LOGICZNE – nic nie ruszamy w koszykach
            if (IsWholesaler(publisherId)) return;

            int A = _wh.GetWholesalerAId();
            int B = _wh.GetWholesalerBId();

            var orderPub = orders.FirstOrDefault(o => o.SupplierId == publisherId);
            if (orderPub == null) return;

            var eans = orderPub.Lines.Select(l => l.Ean).Distinct().ToList();
            var paA = _pa.GetMany(A, eans);
            var paB = _pa.GetMany(B, eans);

            SupplierOrder orderA = orders.FirstOrDefault(o => o.SupplierId == A);
            SupplierOrder orderB = orders.FirstOrDefault(o => o.SupplierId == B);
            if (orderA == null) { orderA = new SupplierOrder { SupplierId = A }; orders.Add(orderA); }
            if (orderB == null) { orderB = new SupplierOrder { SupplierId = B }; orders.Add(orderB); }

            foreach (var kv in shifted)
            {
                if (kv.Key.Item3 != publisherId) continue;

                var storeId = kv.Key.Item1;
                var ean = kv.Key.Item2;
                var qty = kv.Value;
                if (qty <= 0) continue;

                var linePub = orderPub.Lines.FirstOrDefault(l => l.Ean == ean);
                if (linePub == null) continue;

                int cur;
                if (!linePub.QtyPerStore.TryGetValue(storeId, out cur)) cur = 0;
                int take = Math.Min(cur, qty);
                if (take <= 0) continue;

                linePub.QtyPerStore[storeId] = cur - take;
                if (linePub.QtyPerStore.Values.Sum() <= 0) orderPub.Lines.Remove(linePub);

                PriceAvailability paAItem = null, paBItem = null;
                if (paA != null) paA.TryGetValue(ean, out paAItem);
                if (paB != null) paB.TryGetValue(ean, out paBItem);

                int preferred = A;
                int? target = ChooseSupplier(preferred, A, paAItem, B, paBItem);
                if (!target.HasValue) target = A;

                var ord = target.Value == A ? orderA : orderB;
                var pa = target.Value == A ? paAItem : paBItem;

                var line = ord.Lines.FirstOrDefault(l => l.Ean == ean);
                if (line == null)
                {
                    line = new SupplierOrderLine
                    {
                        Ean = ean,
                        Title = _titles.GetTitle(ean),
                        UnitPrice = (pa != null ? pa.Price : 0m)
                    };
                    ord.Lines.Add(line);
                }
                else if (line.UnitPrice <= 0m && pa != null && pa.Price > 0m)
                {
                    line.UnitPrice = pa.Price;
                }

                int old;
                if (!line.QtyPerStore.TryGetValue(storeId, out old)) old = 0;
                line.QtyPerStore[storeId] = old + take;
            }

            orderPub.Lines.RemoveAll(l => l.QtyPerStore.Values.Sum() <= 0);
            orders.RemoveAll(o => o.Lines.Count == 0);
        }

        // ======= MINIMA A/B + KONSOLIDACJA =======

        private void BalanceWholesalersMinima(List<SupplierOrder> orders)
        {
            int A = _wh.GetWholesalerAId();
            int B = _wh.GetWholesalerBId();

            var orderA = orders.FirstOrDefault(o => o.SupplierId == A);
            var orderB = orders.FirstOrDefault(o => o.SupplierId == B);

            decimal minA = _supDir.GetMinOrderValue(A);
            decimal minB = _supDir.GetMinOrderValue(B);

            Func<SupplierOrder, decimal> basketValue = o =>
                o == null ? 0m : o.Lines.Sum(l => l.UnitPrice * l.QtyPerStore.Values.Sum());

            decimal valA = basketValue(orderA);
            decimal valB = basketValue(orderB);
            if (valA >= minA && valB >= minB) return;

            var allEans = (orderA != null ? orderA.Lines : new List<SupplierOrderLine>())
                          .Concat(orderB != null ? orderB.Lines : new List<SupplierOrderLine>())
                          .Select(l => l.Ean).Distinct().ToList();

            var paA = _pa.GetMany(A, allEans);
            var paB = _pa.GetMany(B, allEans);

            var movesAtoB = BuildMoves(orderA, orderB, paA, paB)
                .OrderBy(t => t.Item5)  // loss
                .ThenBy(t => t.Item4)   // toPrice
                .ToList();

            var movesBtoA = BuildMoves(orderB, orderA, paB, paA)
                .OrderBy(t => t.Item5)  // loss
                .ThenBy(t => t.Item4)   // toPrice
                .ToList();

            if (orderA != null && valA < minA && orderB != null && valB > minB)
            {
                foreach (var mv in movesBtoA)
                {
                    MoveLine(mv);
                    valA = basketValue(orderA); valB = basketValue(orderB);
                    if (valA >= minA || valB <= minB) break;
                }
            }
            if (orderB != null && valB < minB && orderA != null && valA > minA)
            {
                foreach (var mv in movesAtoB)
                {
                    MoveLine(mv);
                    valA = basketValue(orderA); valB = basketValue(orderB);
                    if (valB >= minB || valA <= minA) break;
                }
            }

            // konsolidacja jeśli nadal poniżej
            valA = basketValue(orderA); valB = basketValue(orderB);
            if (orderA != null && orderB != null)
            {
                if (valA < minA && valB >= minB)
                {
                    MoveAllPossibleLines(orderA, orderB, paB);
                    _log.Warn("Minima: konsolidacja do B (A nie domyka " + minA.ToString("C") + ").");
                }
                else if (valB < minB && valA >= minA)
                {
                    MoveAllPossibleLines(orderB, orderA, paA);
                    _log.Warn("Minima: konsolidacja do A (B nie domyka " + minB.ToString("C") + ").");
                }
                else if (valA < minA && valB < minB)
                {
                    bool toA = valA >= valB || AvgMargin(orderA, paA) >= AvgMargin(orderB, paB);
                    if (toA) { MoveAllPossibleLines(orderB, orderA, paA); _log.Warn("Minima: oba poniżej – konsolidacja do A."); }
                    else { MoveAllPossibleLines(orderA, orderB, paB); _log.Warn("Minima: oba poniżej – konsolidacja do B."); }
                }
            }

            orders.RemoveAll(o => o.Lines.Sum(l => l.QtyPerStore.Values.Sum()) <= 0);

            IEnumerable<Tuple<SupplierOrder, SupplierOrder, SupplierOrderLine, decimal, decimal>> BuildMoves(
                SupplierOrder from, SupplierOrder to,
                Dictionary<string, PriceAvailability> paFromDict,
                Dictionary<string, PriceAvailability> paToDict)
            {
                if (from == null || to == null) yield break;

                foreach (var l in from.Lines)
                {
                    PriceAvailability pt = null, pf = null;
                    if (paToDict != null) paToDict.TryGetValue(l.Ean, out pt);
                    if (paFromDict != null) paFromDict.TryGetValue(l.Ean, out pf);
                    if (pt == null || !pt.IsAvailable) continue;

                    var loss = ((pf != null ? pf.MarginPct : 0m) - (pt != null ? pt.MarginPct : 0m)); // ujemny = zysk
                    yield return Tuple.Create(from, to, l, (pt != null ? pt.Price : l.UnitPrice), loss);
                }
            }

            void MoveLine(Tuple<SupplierOrder, SupplierOrder, SupplierOrderLine, decimal, decimal> mv)
            {
                mv.Item1.Lines.Remove(mv.Item3);
                var target = mv.Item2.Lines.FirstOrDefault(x => x.Ean == mv.Item3.Ean)
                             ?? new SupplierOrderLine { Ean = mv.Item3.Ean, Title = mv.Item3.Title, UnitPrice = mv.Item4 };
                if (!mv.Item2.Lines.Contains(target)) mv.Item2.Lines.Add(target);
                target.UnitPrice = mv.Item4;

                foreach (var kv in mv.Item3.QtyPerStore)
                {
                    int v;
                    if (!target.QtyPerStore.TryGetValue(kv.Key, out v)) v = 0;
                    target.QtyPerStore[kv.Key] = v + kv.Value;
                }
            }

            void MoveAllPossibleLines(SupplierOrder from, SupplierOrder to, Dictionary<string, PriceAvailability> paToDict)
            {
                if (from == null || to == null) return;
                foreach (var l in from.Lines.ToList())
                {
                    PriceAvailability paTo;
                    if (paToDict != null && paToDict.TryGetValue(l.Ean, out paTo) && paTo.IsAvailable)
                    {
                        MoveLine(Tuple.Create(from, to, l, paTo.Price, 0m));
                    }
                }
            }

            decimal AvgMargin(SupplierOrder o, Dictionary<string, PriceAvailability> paDict)
            {
                if (o == null || o.Lines.Count == 0) return 0m;
                var margins = o.Lines.Select(l =>
                {
                    PriceAvailability pa;
                    return (paDict != null && paDict.TryGetValue(l.Ean, out pa)) ? pa.MarginPct : 0m;
                });
                return margins.DefaultIfEmpty(0m).Average();
            }
        }

        // ======= HELPERS =======

        private SupplierOrder GetOrder(List<SupplierOrder> orders, int supplierId)
        {
            var o = orders.FirstOrDefault(x => x.SupplierId == supplierId);
            if (o == null) { o = new SupplierOrder { SupplierId = supplierId }; orders.Add(o); }
            return o;
        }

        private SupplierOrderLine GetLine(SupplierOrder order, string ean, Func<decimal> priceFactory)
        {
            var l = order.Lines.FirstOrDefault(x => x.Ean == ean);
            if (l == null)
            {
                l = new SupplierOrderLine
                {
                    Ean = ean,
                    Title = _titles.GetTitle(ean),
                    UnitPrice = priceFactory()
                };
                order.Lines.Add(l);
            }
            return l;
        }

        private static void AddQty(Dictionary<int, int> map, int storeId, int qty)
        {
            int cur;
            if (!map.TryGetValue(storeId, out cur)) cur = 0;
            map[storeId] = cur + qty;
        }

        private void Cleanup(List<SupplierOrder> orders)
        {
            foreach (var o in orders) o.Lines.RemoveAll(l => l.QtyPerStore.Values.Sum() <= 0);
            orders.RemoveAll(o => o.Lines.Count == 0);
        }

        // Comparery kluczy Tuple (wydajne i czytelne)
        private sealed class TupleComparer<T1, T2> : IEqualityComparer<Tuple<T1, T2>>
        {
            public static readonly TupleComparer<T1, T2> Default = new TupleComparer<T1, T2>();
            public bool Equals(Tuple<T1, T2> x, Tuple<T1, T2> y)
                => EqualityComparer<T1>.Default.Equals(x.Item1, y.Item1)
                && EqualityComparer<T2>.Default.Equals(x.Item2, y.Item2);
            public int GetHashCode(Tuple<T1, T2> obj)
            {
                unchecked { return (obj.Item1 != null ? obj.Item1.GetHashCode() : 0) * 397 ^ (obj.Item2 != null ? obj.Item2.GetHashCode() : 0); }
            }
        }
        private sealed class TupleComparer<T1, T2, T3> : IEqualityComparer<Tuple<T1, T2, T3>>
        {
            public static readonly TupleComparer<T1, T2, T3> Default = new TupleComparer<T1, T2, T3>();
            public bool Equals(Tuple<T1, T2, T3> x, Tuple<T1, T2, T3> y)
                => EqualityComparer<T1>.Default.Equals(x.Item1, y.Item1)
                && EqualityComparer<T2>.Default.Equals(x.Item2, y.Item2)
                && EqualityComparer<T3>.Default.Equals(x.Item3, y.Item3);
            public int GetHashCode(Tuple<T1, T2, T3> obj)
            {
                unchecked
                {
                    int h = 17;
                    h = h * 31 + (obj.Item1 != null ? obj.Item1.GetHashCode() : 0);
                    h = h * 31 + (obj.Item2 != null ? obj.Item2.GetHashCode() : 0);
                    h = h * 31 + (obj.Item3 != null ? obj.Item3.GetHashCode() : 0);
                    return h;
                }
            }
        }
    }
}
