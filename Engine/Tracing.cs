using System.Collections.Generic;
using AutoOrders.Domain;

namespace AutoOrders.Engine
{
    public sealed class ListTracer : ITracer
    {
        public readonly List<string> Entries = new List<string>();
        public void Info(string msg) => Entries.Add("[INFO] " + msg);
        public void Warn(string msg) => Entries.Add("[WARN] " + msg);
    }
}
