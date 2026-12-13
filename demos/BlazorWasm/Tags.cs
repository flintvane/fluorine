using Fluorine;

namespace BlazorWasm
{
    // A sorted set of tags. Reading Values or Count inside an <Observe> block connects that block to the set,
    // so it renders again whenever a tag is added or removed. No reactor is needed for that.
    public sealed class Tags
    {
        public readonly ReactiveSortedSet<string> Set = new(["blazor", "fluorine", "wasm"]);

        // Added 300 ms after a click, outside any event handler, to show that a change from anywhere is picked up.
        public void AddLater() => Task.Delay(300).ContinueWith(_ => Set.Add("reactive"));

        // Counts the builds of the set section, to see which section renders.
        int _renders;
        public string RenderInfo()
        {
            _renders++;
            Console.WriteLine("set build #" + _renders);
            return "set renders: " + _renders;
        }
    }
}
