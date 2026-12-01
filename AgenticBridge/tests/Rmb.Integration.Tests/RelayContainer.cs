using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Images;
using Rmb.TestSupport;

namespace Rmb.Integration.Tests;

/// <summary>
/// The relay image built from src/Rmb.Relay/Dockerfile and started on the remote Docker host.
/// Shared by all end-to-end tests in one collection.
/// </summary>
public sealed class RelayContainer : IAsyncLifetime
{
    public const int ContainerPort = 8080;
    public const string ImageName = "rmb-relay:m1-test";

    private IFutureDockerImage _image = null!;
    private IContainer _container = null!;

    public string RelayUrl => $"ws://{_container.Hostname}:{_container.GetMappedPublicPort(ContainerPort)}/v1/ws";

    public async ValueTask InitializeAsync()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        _image = new ImageFromDockerfileBuilder()
            .WithDockerfileDirectory(RepositoryPaths.Root)
            .WithDockerfile("src/Rmb.Relay/Dockerfile")
            .WithName(ImageName)
            .WithCleanUp(true)
            .Build();
        await _image.CreateAsync(cancellationToken);

        _container = new ContainerBuilder(_image)
            .WithEnvironment("RELAY_PUBLIC_HOST", "relay.lan.test")
            // Every test pairs from this one address; the S11 limit (20 claims an hour) is tested in Rmb.Relay.Tests.
            .WithEnvironment("RELAY_CLAIM_LIMIT_PER_HOUR", "1000")
            .WithPortBinding(ContainerPort, assignRandomHostPort: true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request.ForPort(ContainerPort).ForPath("/healthz")))
            .Build();
        await _container.StartAsync(cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }

        if (_image is not null)
        {
            await _image.DisposeAsync();
        }
    }
}

[CollectionDefinition(Name)]
public sealed class RelayCollection : ICollectionFixture<RelayContainer>
{
    public const string Name = "Relay container";
}
