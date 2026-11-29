// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Threading.Tasks;

using AetherAprs.Services.Diagnostics;
using AetherAprs.Services.Packets;
using AetherAprs.Services.Platform;
using AetherAprs.Services.Ports;

using Microsoft.Extensions.Logging.Abstractions;

namespace AetherAprs.Tests.Helpers;

/// <summary>
/// Builds the real port runtime over a temporary database: configuration owner,
/// session manager, lifecycle supervisor, ingest queue and forwarding queue, wired
/// the way the composition root wires them.
/// </summary>
internal static class TestPortService
{
    /// <summary>
    /// The port façade together with the telemetry service the composition root
    /// gives it, so a test can observe transmissions and faults the way a real
    /// consumer does.
    /// </summary>
    /// <param name="Service">The façade.</param>
    /// <param name="Telemetry">The runtime telemetry service.</param>
    internal sealed record PortRuntime(PortService Service, PortRuntimeTelemetry Telemetry) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Service.DisposeAsync().ConfigureAwait(false);
            await Telemetry.DisposeAsync().ConfigureAwait(false);
        }
    }

    public static PortService Create(
        TempAppDatabase database,
        IPortSessionManager sessionManager,
        PortServiceCollaborators collaborators) =>
        CreateRuntime(database, sessionManager, collaborators).Service;

    public static PortRuntime CreateRuntime(
        TempAppDatabase database,
        IPortSessionManager sessionManager,
        PortServiceCollaborators collaborators)
    {
        IPortConfigurationService configuration = StoreFactory.CreatePortConfigurationService(
            database,
            collaborators.SecretProtector);

        // The coordinator is the single lifecycle owner, exactly as in the
        // composition root. The controller resolves port settings per connect, so
        // it talks to the manager and the configuration, never back to the facade.
        PortSessionController controller = new(configuration, sessionManager);
        SessionCoordinator supervisor = new(
            controller,
            StoreFactory.CreateSessionStateStore(database),
            diagnosticPersistInterval: TimeSpan.Zero);
        supervisor.InitializeAsync().GetAwaiter().GetResult();

        PacketIngestPipeline ingest = new(
            collaborators.PacketStorageService,
            NullLogger<PacketIngestPipeline>.Instance,
            collaborators.DiagnosticSink,
            collaborators.IngestOptions);
        PortTransmitPolicy transmitPolicy = new(configuration, sessionManager, supervisor);
        DigipeatRouter digipeat = new(
            configuration,
            sessionManager,
            transmitPolicy,
            collaborators.DigipeaterService,
            NullLogger<DigipeatRouter>.Instance,
            collaborators.DiagnosticSink,
            collaborators.DigipeatOptions);

        // The composition root starts these consumers in its startup phase; a test
        // that builds the runtime directly starts them the same way so packet flow
        // is live. StartAsync completes synchronously, so no await is needed here.
        ingest.StartAsync().GetAwaiter().GetResult();
        digipeat.StartAsync().GetAwaiter().GetResult();

        // Runtime telemetry subscribes to the session manager and the forwarding
        // queue, exactly as the composition root wires it.
        PortRuntimeTelemetry telemetry = new(
            sessionManager,
            ingest,
            digipeat,
            NullLogger<PortRuntimeTelemetry>.Instance);

        return new PortRuntime(
            new PortService(
                configuration,
                sessionManager,
                supervisor,
                transmitPolicy,
                ingest,
                digipeat,
                telemetry,
                NullLogger<PortService>.Instance,
                collaborators.PermissionPrompter),
            telemetry);
    }

    /// <summary>
    /// Everything <see cref="PortService"/> needs besides the session manager. A
    /// test overrides only the collaborator it cares about.
    /// </summary>
    internal sealed class PortServiceCollaborators
    {
        public required IPacketStorageService PacketStorageService { get; init; }

        public required IDigipeaterService DigipeaterService { get; init; }

        public required IKeepAliveService KeepAliveService { get; init; }

        public IPortPermissionPrompter? PermissionPrompter { get; init; }

        public IDiagnosticEventSink? DiagnosticSink { get; init; }

        public PacketIngestOptions? IngestOptions { get; init; }

        public DigipeatRouterOptions? DigipeatOptions { get; init; }

        public ISecretProtector? SecretProtector { get; init; }
    }
}
