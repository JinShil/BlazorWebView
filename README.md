# BlazorWebView

BlazorWebView hosts Blazor Hybrid applications in a WebKitGTK view on Linux. It serves the same role in a GTK application as the Windows Forms and WPF `BlazorWebView` controls do in their respective frameworks. [Microsoft's Blazor Hybrid documentation](https://learn.microsoft.com/en-us/aspnet/core/blazor/hybrid/?view=aspnetcore-10.0)

Razor components run in the desktop application's .NET process and render into the embedded web view over a local interop channel. The C# code can access local resources with the permissions of the desktop process. The app runs without a separate web server.

## Why?

BlazorWebView provides a C# host for running Blazor Hybrid on Linux, which is outside the set of platforms officially supported by Microsoft for .NET MAUI. [.NET MAUI supported platforms](https://learn.microsoft.com/en-us/dotnet/maui/supported-platforms?view=net-maui-10.0)

## How?

The implementation draws on [Steve Sanderson's WebWindow](https://github.com/SteveSandersonMS/WebWindow) and uses [ASP.NET Core's WebView infrastructure](https://github.com/dotnet/aspnetcore/tree/main/src/Components/WebView). It calls the system's GTK and WebKitGTK libraries through [Gir.Core](https://gircore.github.io/), so building this repository requires no separate native build step.

## Screenshot

![Blazor Hybrid sample running in a GTK window](./Screens/screenshot.png)

## Demonstration

### Prerequisites

- The .NET 10 SDK. Both projects target `net10.0`.
- A graphical Linux session with GTK 4 and the WebKitGTK 6.0 API. The sample also uses libadwaita 1.

On Ubuntu 26.10, 26.04 LTS, and 24.04 LTS, install the SDK and native dependencies with `apt`. The WebKitGTK and libadwaita packages pull in GTK 4. [.NET installation on Ubuntu](https://learn.microsoft.com/en-us/dotnet/core/install/linux-ubuntu-install) · [WebKitGTK package](https://packages.ubuntu.com/resolute/amd64/libwebkitgtk-6.0-4) · [libadwaita package](https://packages.ubuntu.com/ca/resolute/libadwaita-1-0)

```sh
sudo apt update
sudo apt install dotnet-sdk-10.0 libwebkitgtk-6.0-4 libadwaita-1-0
```

### Using a Linux terminal

```sh
git clone https://github.com/JinShil/BlazorWebView.git
cd BlazorWebView/WebKitGtk.Test
dotnet run
```

### Using WSL 2

Run the Linux terminal commands inside a distribution with WSL 2 GUI support. [Repository setup notes](./WSL2.md) · [Microsoft's WSL GUI documentation](https://learn.microsoft.com/en-us/windows/wsl/tutorials/gui-apps)

### Using Visual Studio Code

With Microsoft's C# extension installed, open the repository in Visual Studio Code on Linux and press **F5** to build and debug the sample.

### Debugging a remote ARM Linux device from Visual Studio

The sample project defines a `Remote ARM Linux` launch profile in [`launchSettings.json`](./WebKitGtk.Test/Properties/launchSettings.json). It uses Comfile Technology's Remote .NET Debugger extension for Visual Studio on Windows. Set the remote host and user, install the .NET 10 runtime and native dependencies on the target, and follow the extension's setup instructions for SSH and `vsdbg`. [Remote .NET Debugger documentation](https://www.comfilewiki.co.kr/en/doku.php?id=comfilepi:dotnet_core_development:remote_debugger:index)

## Usage

Reference the [WebKitGtk project](./WebKitGtk/WebKitGtk.csproj) from your GTK 4 application. The sample's [`Program.cs`](./WebKitGtk.Test/Program.cs) shows how to register the root Razor component and HTML host page with `AddBlazorWebViewOptions`, initialize WebKit, and add a `BlazorWebView` to a GTK window.

## Related NuGet package

Ferenc Czirok maintains a separate package derived from this project. [WebKit.BlazorWebView.GirCore on NuGet](https://www.nuget.org/packages/WebKit.BlazorWebView.GirCore/)
