using System.Reflection;
using Xunit.Sdk;
using Xunit.v3;

[assembly: TestFramework(typeof(Kugg.Tests.ParallelTestFramework))]

namespace Kugg.Tests;

/// <summary>
/// xUnit runs the tests of one class one after another. Most tests here wait on git, a shell or a
/// timer, so a class with sixty of them took a minute while the other cores sat idle. This framework
/// puts every test in a collection of its own, so they run side by side, still no more at once than
/// there are cores: xUnit's own <c>parallelMode: all</c> starts every test at once, and five hundred
/// gits fighting for the disk are slower than one after another. Each test already gets its own
/// instance of its class and its own folder; a class that must not run in parallel says so with
/// <c>[Collection]</c> and keeps xUnit's own behaviour.
/// </summary>
public sealed class ParallelTestFramework : XunitTestFramework
{
    public ParallelTestFramework() { }

    public ParallelTestFramework(string? configFileName) : base(configFileName) { }

    protected override ITestFrameworkDiscoverer CreateDiscoverer(Assembly assembly) =>
        new Discoverer(((XunitTestFrameworkDiscoverer)base.CreateDiscoverer(assembly)).TestAssembly);

    private sealed class Discoverer(IXunitTestAssembly assembly) : XunitTestFrameworkDiscoverer(assembly)
    {
        // A PostgreSQL run installs one process-wide provider for the selected
        // scenarios. Keep ordinary file tests in their usual parallel collections.
        private readonly XunitTestCollection? _postgres = TestHome.Postgres == null ? null :
            new(assembly, typeof(StorageRegressionCollection), true, nameof(StorageRegressionCollection));

        protected override ValueTask<bool> FindTestsForMethod(IXunitTestMethod testMethod, ITestFrameworkDiscoveryOptions discoveryOptions,
            Func<ITestCase, ValueTask<bool>> discoveryCallback)
        {
            var type = testMethod.TestClass.Class;
            if (type.GetCustomAttributes(inherit: true).Any(a => a.GetType().Name.StartsWith("CollectionAttribute", StringComparison.Ordinal)))
                return base.FindTestsForMethod(testMethod, discoveryOptions, discoveryCallback);

            var collection = _postgres != null && testMethod.Method.GetCustomAttributes<TraitAttribute>()
                .Any(trait => trait is { Name: "Storage", Value: "Regression" })
                ? _postgres
                : new XunitTestCollection(TestAssembly, null, false, $"{type.FullName}.{testMethod.MethodName}");
            var own = new XunitTestMethod(new XunitTestClass(type, collection), testMethod.Method, testMethod.TestMethodArguments);
            return base.FindTestsForMethod(own, discoveryOptions, discoveryCallback);
        }
    }
}
