using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using DryIoc;
using DryIoc.Microsoft.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using NzbDrone.Common.Composition;

namespace NzbDrone.Core.Test.Composition;

[TestFixture]
public class ContainerExtensionsTest
{
    public interface ICustomService
    {
    }

    public class DisposableService : ICustomService, IDisposable
    {
        public bool Disposed { get; private set; }

        public void Dispose()
        {
            Disposed = true;
        }
    }

    public class OtherCustomService : ICustomService
    {
    }

    public class AsyncDisposableService : ICustomService, IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    public class ComparableService : ICustomService, IComparable, IComparable<ComparableService>, IEquatable<ComparableService>
    {
        public int CompareTo(object obj) => obj is ComparableService other ? CompareTo(other) : 1;

        public int CompareTo(ComparableService other) => other == null ? 1 : 0;

        public bool Equals(ComparableService other) => other != null;

        public override bool Equals(object obj) =>
            obj != null && obj.GetType() == typeof(ComparableService) && Equals((ComparableService)obj);

        public override int GetHashCode() => 0;
    }

    public class OnlyDisposableService : IDisposable
    {
        public void Dispose()
        {
        }
    }

    public class PlainPocoService
    {
    }

    [Singleton]
    public class SingletonConcreteService
    {
    }

    [Transient]
    public class TransientCustomService : ICustomService
    {
    }

    [Scoped]
    public class ScopedCustomService : ICustomService
    {
    }

    [Singleton]
    [Transient]
    public class ConflictingLifetimeService : ICustomService
    {
    }

    public interface IGenericCustomService<T>
    {
    }

    public class OpenGenericCustomService<T> : IGenericCustomService<T>
    {
    }

    [Test]
    public void AutoAddServices_second_pass_does_not_duplicate_interface_registrations()
    {
        var container = new Container(rules => rules.WithNzbDroneRules());

        container.AutoAddServices(new[] { typeof(DisposableService) });
        container.AutoAddServices(new[] { typeof(DisposableService) });

        var services = container.Resolve<IEnumerable<ICustomService>>();
        Assert.That(services.Count(), Is.EqualTo(1));
    }

    [Test]
    public void AutoAddServices_registers_each_implementation_of_a_shared_interface()
    {
        var container = new Container(rules => rules.WithNzbDroneRules());

        container.AutoAddServices(new[] { typeof(DisposableService), typeof(OtherCustomService) });
        container.AutoAddServices(new[] { typeof(DisposableService), typeof(OtherCustomService) });

        var services = container.Resolve<IEnumerable<ICustomService>>().Select(service => service.GetType()).ToList();
        Assert.That(services, Is.EquivalentTo(new[] { typeof(DisposableService), typeof(OtherCustomService) }));
    }

    [Test]
    public void AutoAddServices_does_not_register_open_generic_type_definitions()
    {
        var container = new Container(rules => rules.WithNzbDroneRules());

        container.AutoAddServices(new[] { typeof(OpenGenericCustomService<>) });

        Assert.That(container.IsRegistered(typeof(OpenGenericCustomService<>)), Is.False);
        Assert.That(container.IsRegistered(typeof(IGenericCustomService<>)), Is.False);
        Assert.That(container.IsRegistered<IGenericCustomService<string>>(), Is.False);
    }

    [Test]
    public void AutoAddServices_does_not_register_IDisposable_as_service_contract()
    {
        var container = new Container(rules => rules.WithNzbDroneRules());

        container.AutoAddServices(new[] { typeof(DisposableService) });

        Assert.That(container.IsRegistered<IDisposable>(), Is.False);
        Assert.That(container.IsRegistered<ICustomService>(), Is.True);
        Assert.That(container.IsRegistered<DisposableService>(), Is.True);

        var resolved = container.Resolve<ICustomService>();
        Assert.That(resolved, Is.InstanceOf<DisposableService>());
    }

    [Test]
    public void AutoAddServices_does_not_register_IAsyncDisposable_as_service_contract()
    {
        var container = new Container(rules => rules.WithNzbDroneRules());

        container.AutoAddServices(new[] { typeof(AsyncDisposableService) });

        Assert.That(container.IsRegistered<IAsyncDisposable>(), Is.False);
        Assert.That(container.IsRegistered<ICustomService>(), Is.True);
    }

    [Test]
    public void AutoAddServices_does_not_register_IComparable_or_IEquatable()
    {
        var container = new Container(rules => rules.WithNzbDroneRules());

        container.AutoAddServices(new[] { typeof(ComparableService) });

        Assert.That(container.IsRegistered<IComparable>(), Is.False);
        Assert.That(container.IsRegistered<IComparable<ComparableService>>(), Is.False);
        Assert.That(container.IsRegistered<IEquatable<ComparableService>>(), Is.False);
        Assert.That(container.IsRegistered<ICustomService>(), Is.True);
    }

    [Test]
    public void AutoAddServices_does_not_register_interface_less_types_without_explicit_reuse_attribute()
    {
        var container = new Container(rules => rules.WithNzbDroneRules());

        container.AutoAddServices(new[] { typeof(OnlyDisposableService), typeof(PlainPocoService) });

        Assert.That(container.IsRegistered<IDisposable>(), Is.False);
        Assert.That(container.IsRegistered<OnlyDisposableService>(), Is.False);
        Assert.That(container.IsRegistered<PlainPocoService>(), Is.False);
    }

    [Test]
    public void AutoAddServices_registers_interface_less_types_with_explicit_reuse_attribute()
    {
        var container = new Container(rules => rules.WithNzbDroneRules());

        container.AutoAddServices(new[] { typeof(SingletonConcreteService) });

        Assert.That(container.IsRegistered<SingletonConcreteService>(), Is.True);

        var instance1 = container.Resolve<SingletonConcreteService>();
        var instance2 = container.Resolve<SingletonConcreteService>();
        Assert.That(instance1, Is.SameAs(instance2));
    }

    [Test]
    public void AutoAddServices_respects_Transient_attribute()
    {
        var container = new Container(rules => rules.WithNzbDroneRules());

        container.AutoAddServices(new[] { typeof(TransientCustomService) });

        var instance1 = container.Resolve<ICustomService>();
        var instance2 = container.Resolve<ICustomService>();

        Assert.That(instance1, Is.Not.SameAs(instance2));
    }

    [Test]
    public void AutoAddServices_respects_Scoped_attribute()
    {
        var container = new Container(rules => rules.WithNzbDroneRules());

        container.AutoAddServices(new[] { typeof(ScopedCustomService) });

        using var scope1 = container.OpenScope();
        var instance1 = scope1.Resolve<ICustomService>();
        var instance1b = scope1.Resolve<ICustomService>();
        Assert.That(instance1, Is.SameAs(instance1b));

        using var scope2 = container.OpenScope();
        var instance2 = scope2.Resolve<ICustomService>();
        Assert.That(instance1, Is.Not.SameAs(instance2));
    }

    [Test]
    public void AutoAddServices_throws_when_multiple_lifetime_attributes_are_present()
    {
        var container = new Container(rules => rules.WithNzbDroneRules());

        var ex = Assert.Throws<InvalidOperationException>(() =>
            container.AutoAddServices(new[] { typeof(ConflictingLifetimeService) }));

        Assert.That(ex.Message, Does.Contain(nameof(ConflictingLifetimeService)));
        Assert.That(ex.Message, Does.Contain("multiple lifetime attributes"));
    }

    [Test]
    public void AutoAddServices_registers_every_implementation_and_keeps_that_instance_on_rescan()
    {
        var container = new Container(rules => rules.WithNzbDroneRules());
        var types = new[] { typeof(MultiA), typeof(MultiB), typeof(MultiC) };

        container.AutoAddServices(types);
        var first = container.Resolve<IEnumerable<IMultiContract>>().ToList();
        Assert.That(first.Select(service => service.GetType()), Is.EquivalentTo(types));

        var firstA = first.OfType<MultiA>().Single();
        container.AutoAddServices(types);
        var second = container.Resolve<IEnumerable<IMultiContract>>().ToList();

        Assert.That(second, Has.Count.EqualTo(types.Length));
        Assert.That(second.Select(service => service.GetType()), Is.EquivalentTo(types));
        Assert.That(second.OfType<MultiA>().Single(), Is.SameAs(firstA));
    }

    [Test]
    public void optional_delegates_and_framework_types_keep_their_declared_defaults()
    {
        var container = new Container(rules => rules.WithNzbDroneRules());
        container.AutoAddServices(new[] { typeof(ProbeDependency) });

        var service = container.Resolve<OptionalSeamService>();
        Assert.That(service.Dependency, Is.InstanceOf<ProbeDependency>());
        Assert.That(service.Probe, Is.Null);
        Assert.That(service.Address, Is.Null);

        var twoCtor = container.Resolve<TwoCtorService>();
        Assert.That(twoCtor.UsedHttpClient, Is.False);

        Assert.Throws<ContainerException>(() => container.Resolve<RequiredAddressService>());
    }

    [Test]
    public void add_http_client_does_not_fill_optional_http_client_seams()
    {
        var container = new Container(rules => rules.WithNzbDroneRules());
        container.AutoAddServices(new[] { typeof(ProbeDependency) });

        var services = new ServiceCollection();
        services.AddHttpClient();
        var factory = new DryIocServiceProviderFactory(container);
        using var adapted = factory.CreateBuilder(services);

        var webhook = adapted.Container.Resolve<OptionalHttpClientService>();
        Assert.That(webhook.Client, Is.Null);
        Assert.That(webhook.Timeout, Is.Null);
        Assert.That(webhook.AllowLoopback, Is.False);
    }

    [Test]
    public void microsoft_dependency_injection_adapter_keeps_optional_delegate_defaults()
    {
        var container = new Container(rules => rules.WithNzbDroneRules());
        container.AutoAddServices(new[] { typeof(ProbeDependency) });

        var factory = new DryIocServiceProviderFactory(container);
        using var adapted = factory.CreateBuilder(new ServiceCollection());

        var service = adapted.Container.Resolve<OptionalSeamService>();
        Assert.That(service.Dependency, Is.InstanceOf<ProbeDependency>());
        Assert.That(service.Probe, Is.Null);
    }

    public interface IMultiContract
    {
    }

    public class MultiA : IMultiContract
    {
    }

    public class MultiB : IMultiContract
    {
    }

    public class MultiC : IMultiContract
    {
    }

    public interface IProbeDependency
    {
    }

    public class ProbeDependency : IProbeDependency
    {
    }

    public class OptionalSeamService
    {
        public OptionalSeamService(
            IProbeDependency dependency = null,
            Func<CancellationToken, Task<string>> probe = null,
            IPAddress address = null)
        {
            Dependency = dependency;
            Probe = probe;
            Address = address;
        }

        public IProbeDependency Dependency { get; }

        public Func<CancellationToken, Task<string>> Probe { get; }

        public IPAddress Address { get; }
    }

    public class RequiredAddressService
    {
        public RequiredAddressService(IPAddress address)
        {
            Address = address;
        }

        public IPAddress Address { get; }
    }

    public class TwoCtorService
    {
        public TwoCtorService()
        {
        }

        public TwoCtorService(HttpClient client)
        {
            UsedHttpClient = client != null;
        }

        public bool UsedHttpClient { get; }
    }

    public class OptionalHttpClientService
    {
        public OptionalHttpClientService(HttpClient client = null, TimeSpan? timeout = null, bool allowLoopback = false)
        {
            Client = client;
            Timeout = timeout;
            AllowLoopback = allowLoopback;
        }

        public HttpClient Client { get; }

        public TimeSpan? Timeout { get; }

        public bool AllowLoopback { get; }
    }
}
