// Test helper: keeps one processor core busy so SpeedTests has something to find. Ends by itself.
var clock = System.Diagnostics.Stopwatch.StartNew();
while (clock.Elapsed.TotalSeconds < 40) { }
