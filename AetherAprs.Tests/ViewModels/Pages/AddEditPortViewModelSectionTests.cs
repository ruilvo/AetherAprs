// This file is part of AetherAprs
// SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
// SPDX-License-Identifier: GPL-3.0-or-later

using AetherAprs.Configuration;
using AetherAprs.Services.Bluetooth;
using AetherAprs.Services.Platform;
using AetherAprs.Services.Ports;
using AetherAprs.Services.UI;
using AetherAprs.Transports.Kiss;
using AetherAprs.ViewModels.Components;
using AetherAprs.ViewModels.Pages;

using NSubstitute;

using Xunit;

namespace AetherAprs.Tests.ViewModels.Pages;

public sealed class AddEditPortViewModelSectionTests
{
    [Theory]
    [InlineData(PortType.AprsIs)]
    [InlineData(PortType.Kiss)]
    [InlineData(PortType.Afsk)]
    public void EveryPortType_ShowsExactlyOneSection(PortType type)
    {
        AddEditPortViewModel viewModel = CreateViewModel();

        viewModel.SelectedPortSettingsType = type;

        bool[] sections =
        [
            viewModel.IsAprsIsSectionVisible,
            viewModel.IsKissSectionVisible,
            viewModel.IsAfskSectionVisible
        ];
        Assert.Single(sections, visible => visible);
    }

    [Theory]
    [InlineData(KissTransportKind.Tcp)]
    [InlineData(KissTransportKind.BluetoothLe)]
    [InlineData(KissTransportKind.BluetoothClassicSpp)]
    public void EveryKissTransport_ShowsExactlyOneTransportSection(KissTransportKind kind)
    {
        AddEditPortViewModel viewModel = CreateViewModel();
        viewModel.SelectedPortSettingsType = PortType.Kiss;

        viewModel.SelectedKissTransportKind = kind;

        bool[] sections =
        [
            viewModel.IsTcpSectionVisible,
            viewModel.IsBluetoothLeSectionVisible,
            viewModel.IsBluetoothClassicSectionVisible
        ];
        Assert.Single(sections, visible => visible);
    }

    private static AddEditPortViewModel CreateViewModel() => new(
        Substitute.For<INavigationService>(),
        Substitute.For<IPortService>(),
        Substitute.For<IRuntimePortTelemetry>(),
        new KissStreamFactory([]),
        Substitute.For<IBluetoothLeScanner>(),
        Substitute.For<IBluetoothClassicDeviceProvider>(),
        new AprsIsFilterBuilderViewModel());
}
