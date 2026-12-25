using System.Reflection;

namespace TwoSolution.LocalAiPilot.Tests;

/// <summary>Marks a test class: the runner calls every public Test* method (void or Task) of it.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class UseCaseAttribute(string title) : Attribute { public string Title { get; } = title; }

/// <summary>The checks; a failed one throws.</summary>
public static class Assert
{
    public static void True(bool c, string what = "") { if (!c) throw new Exception("expected true " + what); }
    public static void False(bool c, string what = "") { if (c) throw new Exception("expected false " + what); }
    public static void Null(object? o, string what = "") { if (o is not null) throw new Exception($"expected null, got <{o}> {what}"); }
    public static T NotNull<T>(T? o, string what = "") where T : class => o ?? throw new Exception("expected a value " + what);
    public static void Equal<T>(T expected, T actual, string what = "")
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"expected <{expected}> got <{actual}> {what}");
    }
    public static void Near(double expected, double actual, double tol = 0.051, string what = "")
    {
        if (Math.Abs(expected - actual) > tol) throw new Exception($"expected <{expected}> got <{actual}> {what}");
    }
    public static void Seq<T>(IEnumerable<T> expected, IEnumerable<T> actual, string what = "")
    {
        if (!expected.SequenceEqual(actual)) throw new Exception($"expected [{string.Join(", ", expected)}] got [{string.Join(", ", actual)}] {what}");
    }
    public static void Contains(string part, string text) { if (!text.Contains(part)) throw new Exception($"<{part}> not in <{text}>"); }
    public static void NotContains(string part, string text) { if (text.Contains(part)) throw new Exception($"<{part}> must not be in <{text}>"); }
    public static void In<T>(T item, IEnumerable<T> items, string what = "")
    {
        if (!items.Contains(item)) throw new Exception($"<{item}> not in [{string.Join(", ", items)}] {what}");
    }
    public static void NotIn<T>(T item, IEnumerable<T> items, string what = "")
    {
        if (items.Contains(item)) throw new Exception($"<{item}> must not be in [{string.Join(", ", items)}] {what}");
    }
    public static void Throws<TEx>(Action a) where TEx : Exception
    {
        try { a(); } catch (TEx) { return; }
        throw new Exception("expected " + typeof(TEx).Name);
    }
}

/// <summary>Calls every public Test* method of every [UseCase] class; prints "N passed, M failed". An argument filters
/// the classes by name.</summary>
public static class Runner
{
    public static async Task<int> Main(string[] args)
    {
        int passed = 0, failed = 0;
        var filter = args.FirstOrDefault();
        foreach (var t in typeof(Runner).Assembly.GetTypes().Where(t => t.GetCustomAttribute<UseCaseAttribute>() is not null)
                                                            .Where(t => filter is null || t.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                                                            .OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            Console.WriteLine($"{t.GetCustomAttribute<UseCaseAttribute>()!.Title} ({t.Name})");
            foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.Instance).Where(m => m.Name.StartsWith("Test", StringComparison.Ordinal))
                               .OrderBy(m => m.Name, StringComparer.Ordinal))
            {
                try
                {
                    var r = m.Invoke(Activator.CreateInstance(t), null);
                    if (r is Task task) await task;
                    passed++;
                    Console.WriteLine($"  ok   {m.Name}");
                }
                catch (Exception ex)
                {
                    var e = ex is TargetInvocationException { InnerException: { } inner } ? inner : ex;
                    failed++;
                    Console.WriteLine($"  FAIL {m.Name}: {e.Message}");
                }
            }
        }
        Console.WriteLine($"\n{passed} passed, {failed} failed");
        return failed == 0 ? 0 : 1;
    }
}
