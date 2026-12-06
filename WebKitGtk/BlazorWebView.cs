using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using System.Runtime.Versioning;
using System.Web;
using WebKit;
using Uri = System.Uri;

namespace WebKitGtk;

[UnsupportedOSPlatform("OSX")]
[UnsupportedOSPlatform("Windows")]
public class BlazorWebView : WebView
{
	// Keep the public constructor available to existing callers while GirCore supports it.
#pragma warning disable GirCore1007
	public BlazorWebView(IServiceProvider serviceProvider)
#pragma warning restore GirCore1007
	{
		_ = new WebViewManager(this, serviceProvider);
	}
}

[UnsupportedOSPlatform("OSX")]
[UnsupportedOSPlatform("Windows")]
class WebViewManager : Microsoft.AspNetCore.Components.WebView.WebViewManager
{
	const string Scheme = "app";
	const string BridgeWorld = "blazor-webview";
	static readonly Uri BaseUri = new($"{Scheme}://localhost/");

	public WebViewManager(WebView webView, IServiceProvider serviceProvider) : base(
		serviceProvider,
		Dispatcher.CreateDefault(),
		BaseUri,
		new PhysicalFileProvider(serviceProvider.GetRequiredService<BlazorWebViewOptions>().ContentRoot),
		new(),
		serviceProvider.GetRequiredService<BlazorWebViewOptions>().RelativeHostPath)
	{
		var options = serviceProvider.GetRequiredService<BlazorWebViewOptions>();
		_relativeHostPath = options.RelativeHostPath;
		var rootComponent = options.RootComponent;
		_logger = serviceProvider.GetService<ILogger<WebViewManager>>();

		_webView = webView;

		// This is necessary to automatically serve the files in the `_framework` virtual folder.
		// Using `file://` will cause the webview to look for the `_framework` files on the file system,
		// and it won't find them.
		if (_webView.WebContext is null)
		{
			throw new Exception("WebView.WebContext is null");
		}
		_webView.WebContext.RegisterUriScheme(Scheme, HandleUriScheme);

		Dispatcher.InvokeAsync(async () =>
		{
			await AddRootComponentAsync(rootComponent, "#app", ParameterView.Empty);
		});

		var ucm = webView.GetUserContentManager();
		string[] appPages = [BaseUri.AbsoluteUri + "*"];

		// The native handler is visible throughout its script world. Only this relay, injected
		// into the top-level app document, has access to it.
		using var relayScript = UserScript.NewForWorld(
			"""
				if (window.location.port === "") {
				    window.addEventListener("blazor-webview-send", event => {
				        if (typeof event.data === "string") {
				            window.webkit.messageHandlers.webview.postMessage(event.data);
				        }
				    });
				}
			""",
			UserContentInjectedFrames.TopFrame,
			UserScriptInjectionTime.Start,
			BridgeWorld,
			appPages,
			null);
		ucm.AddScript(relayScript);

		using var pageScript = UserScript.New(
			source:
			"""
					(() => {
					    const callbacks = [];

					    window.__dispatchMessageCallback = message => {
					        callbacks.forEach(callback => callback(message));
					    };

					    window.external = {
					        sendMessage(message) {
					            window.dispatchEvent(new MessageEvent("blazor-webview-send", { data: message }));
					        },
					        receiveMessage(callback) {
					            callbacks.push(callback);
					        }
					    };
					})();
			""",
			injectedFrames: UserContentInjectedFrames.TopFrame,
			injectionTime: UserScriptInjectionTime.Start,
			appPages,
			null);
		ucm.AddScript(pageScript);

		UserContentManager.ScriptMessageReceivedSignal.Connect(ucm, (_, signalArgs) =>
		{
			if (Uri.TryCreate(_webView.GetUri(), UriKind.Absolute, out var sourceUri) &&
				BaseUri.IsBaseOf(sourceUri) && signalArgs.Value.IsString())
			{
				MessageReceived(sourceUri, signalArgs.Value.ToString());
			}
		}, true, "webview");

		if (!ucm.RegisterScriptMessageHandler("webview", BridgeWorld))
		{
			throw new Exception("Could not register script message handler");
		}

		Navigate("/");
	}

	readonly WebView _webView;
	readonly string _relativeHostPath;
	readonly ILogger<WebViewManager>? _logger;

	void HandleUriScheme(URISchemeRequest request)
	{
		if (request.GetScheme() != Scheme)
		{
			throw new Exception($"Invalid scheme \"{request.GetScheme()}\"");
		}

		var uri = request.GetUri();
		if (request.GetPath() == "/")
		{
			uri += _relativeHostPath;
		}

		_logger?.LogDebug($"Fetching \"{uri}\"");

		if (TryGetResponseContent(uri, false, out var statusCode, out var statusMessage, out var content, out var headers))
		{
			using var responseContent = content;
			using var ms = new MemoryStream();
			responseContent.CopyTo(ms);
			using var bytes = GLib.Bytes.New(ms.GetBuffer().AsSpan(0, (int)ms.Length));
			using var inputStream = Gio.MemoryInputStream.NewFromBytes(bytes);
			request.Finish(inputStream, ms.Length, headers["Content-Type"]);
		}
		else
		{
			throw new Exception($"Failed to serve \"{uri}\". {statusCode} - {statusMessage}");
		}
	}

	protected override void NavigateCore(Uri absoluteUri)
	{
		_logger?.LogDebug($"Navigating to \"{absoluteUri}\"");
		_webView.LoadUri(absoluteUri.ToString());
	}

	protected override void SendMessage(string message)
	{
		// Blazor can send messages from a worker thread after an async render or JS interop.
		GLib.Functions.IdleAdd(GLib.Constants.PRIORITY_DEFAULT, () =>
		{
			_ = DispatchMessageAsync(message);
			return false;
		});
	}

	async Task DispatchMessageAsync(string message)
	{
		// Check the document at evaluation time because navigation can occur after a message is queued.
		var script = $$"""
			if (this.location.protocol === "{{BaseUri.Scheme}}:" && this.location.host === "{{BaseUri.Authority}}") {
			    this.__dispatchMessageCallback?.("{{HttpUtility.JavaScriptStringEncode(message)}}");
			}
			""";
		_logger?.LogDebug($"Dispatching `{script}`");
		try
		{
			_ = await _webView.EvaluateJavascriptAsync(script);
		}
		catch (Exception exception)
		{
			_logger?.LogError(exception, "Failed to dispatch a Blazor WebView message.");
		}
	}
}
