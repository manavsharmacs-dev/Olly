using System;
using System.Collections.Generic;
using System.Reflection;

namespace OllyTests
{
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class TestAttribute : Attribute { }

    public sealed class AssertFailed : Exception
    {
        public AssertFailed(string m) : base(m) { }
    }

    public static class Assert
    {
        public static void True(bool cond, string msg = "expected true")
        {
            if (!cond) throw new AssertFailed(msg);
        }

        public static void False(bool cond, string msg = "expected false") => True(!cond, msg);

        public static void Equal<T>(T expected, T actual, string msg = "")
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
                throw new AssertFailed("expected <" + expected + "> but got <" + actual + "> " + msg);
        }

        public static void Near(double expected, double actual, double tol, string msg = "")
        {
            if (double.IsNaN(actual) || Math.Abs(expected - actual) > tol)
                throw new AssertFailed("expected " + expected + " ± " + tol + " but got " + actual + " " + msg);
        }

        public static void Contains(string needle, string haystack)
        {
            if (haystack == null || !haystack.Contains(needle))
                throw new AssertFailed("expected text to contain \"" + needle + "\" but was: " + haystack);
        }

        public static void Throws<TEx>(Action a) where TEx : Exception
        {
            try { a(); }
            catch (TEx) { return; }
            catch (Exception e) { throw new AssertFailed("expected " + typeof(TEx).Name + " but got " + e.GetType().Name); }
            throw new AssertFailed("expected " + typeof(TEx).Name + " but nothing was thrown");
        }
    }

    public static class Program
    {
        public static int Main(string[] args)
        {
            int passed = 0, failed = 0;
            var failures = new List<string>();
            foreach (Type type in typeof(Program).Assembly.GetTypes())
            {
                foreach (MethodInfo m in type.GetMethods(BindingFlags.Public | BindingFlags.Static))
                {
                    if (m.GetCustomAttributes(typeof(TestAttribute), false).Length == 0) continue;
                    string name = type.Name + "." + m.Name;
                    if (args.Length > 0 && !name.Contains(args[0])) continue;
                    OllyCore.Rng.Source = new Random(12345);
                    OllyCore.Http.Getter = (url, h) => throw new InvalidOperationException("Network disabled in tests: " + url);
                    try
                    {
                        m.Invoke(null, null);
                        passed++;
                        Console.WriteLine("  ok   " + name);
                    }
                    catch (TargetInvocationException tie)
                    {
                        failed++;
                        Exception e = tie.InnerException ?? tie;
                        failures.Add(name + ": " + e.GetType().Name + ": " + e.Message + "\n" + e.StackTrace);
                        Console.WriteLine("  FAIL " + name + ": " + e.Message);
                    }
                }
            }
            Console.WriteLine();
            foreach (string f in failures) Console.WriteLine("FAILED " + f + "\n");
            Console.WriteLine(passed + " passed, " + failed + " failed");
            return failed == 0 && passed > 0 ? 0 : 1;
        }
    }
}
