using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using System.Web;
using WebKit;
using Uri = System.Uri;

namespace WebKitGtk;

[UnsupportedOSPlatform("OSX")]
[UnsupportedOSPlatform("Windows")]
public class BlazorWebView : WebView, IAsyncDisposable
{
	static readonly ConditionalWeakTable<WebContext, object> RegisteredContexts = new();
	readonly WebViewManager _manager;

	// Keep the public constructor available to existing callers while GirCore supports it.
#pragma warning disable GirCore1007
	public BlazorWebView(IServiceProvider serviceProvider)
#pragma warning restore GirCore1007
	{
		var options = serviceProvider.GetRequiredService<BlazorWebViewOptions>();
		_manager = new WebViewManager(this, serviceProvider, options, new PhysicalFileProvider(options.ContentRoot));

		var context = WebContext ?? throw new InvalidOperationException("WebView.WebContext is null");
		// A context accepts only one handler per scheme. Route each request back to its own view.
		RegisteredContexts.GetValue(context, static context =>
		{
			context.RegisterUriScheme(WebViewManager.Scheme, RouteUriSchemeRequest);
			return new object();
		});

		OnDestroy += static (sender, args) =>
		{
			if (sender is BlazorWebView view)
			{
				_ = view._manager.StopAsync();
			}
		};
		_manager.Navigate("/");
	}

	/// <summary>Releases the view and waits for Blazor components and scoped services to finish disposing.</summary>
	/// <remarks>Like other widget lifecycle operations, call this on the GTK thread.</remarks>
	public ValueTask DisposeAsync()
	{
		var cleanup = _manager.StopAsync();
		base.Dispose();
		return new ValueTask(cleanup);
	}

	public override void Dispose() => _ = DisposeAsync();

	static void RouteUriSchemeRequest(URISchemeRequest request)
	{
		if (request.GetWebView() is BlazorWebView view && !view._manager.IsStopping)
		{
			view._manager.HandleUriScheme(request);
			return;
		}

		using var error = GLib.Error.NewLiteral(Gio.Functions.IoErrorQuark(), (int)Gio.IOErrorEnum.NotSupported,
			"No active BlazorWebView is available for the app URI request.");
		request.FinishError(error);
	}
}

[UnsupportedOSPlatform("OSX")]
[UnsupportedOSPlatform("Windows")]
class WebViewManager : Microsoft.AspNetCore.Components.WebView.WebViewManager
{
	internal const string Scheme = "app";
	const string BridgeWorld = "blazor-webview";
	static readonly Uri BaseUri = new($"{Scheme}://localhost/");

	public WebViewManager(WebView webView, IServiceProvider serviceProvider, BlazorWebViewOptions options, PhysicalFileProvider files) : base(
		serviceProvider,
		Dispatcher.CreateDefault(),
		BaseUri,
		files,
		new(),
		options.RelativeHostPath)
	{
		_files = files;
		_relativeHostPath = options.RelativeHostPath;
		var rootComponent = options.RootComponent;
		_logger = serviceProvider.GetService<ILogger<WebViewManager>>();

		_webView = webView;

		Dispatcher.InvokeAsync(async () =>
		{
			await AddRootComponentAsync(rootComponent, "#app", ParameterView.Empty);
		});

		_contentManager = webView.GetUserContentManager();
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
		_contentManager.AddScript(relayScript);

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
		_contentManager.AddScript(pageScript);

		if (!_contentManager.RegisterScriptMessageHandler("webview", BridgeWorld))
		{
			throw new Exception("Could not register script message handler");
		}
		UserContentManager.ScriptMessageReceivedSignal.Connect(_contentManager, HandleScriptMessage, true, "webview");
	}

	readonly WebView _webView;
	readonly PhysicalFileProvider _files;
	readonly UserContentManager _contentManager;
	readonly string _relativeHostPath;
	readonly ILogger<WebViewManager>? _logger;
	Task? _cleanup;

	internal bool IsStopping { get; private set; }

	internal Task StopAsync()
	{
		if (IsStopping)
		{
			return _cleanup ?? Task.CompletedTask;
		}

		IsStopping = true;
		UserContentManager.ScriptMessageReceivedSignal.Disconnect(_contentManager, HandleScriptMessage);
		_contentManager.UnregisterScriptMessageHandler("webview", BridgeWorld);
		return _cleanup = DisposeBlazorAsync();
	}

	async Task DisposeBlazorAsync()
	{
		try
		{
			await Dispatcher.InvokeAsync(() => DisposeAsync().AsTask());
		}
		catch (Exception exception)
		{
			_logger?.LogError(exception, "Failed to dispose the Blazor WebView.");
			throw;
		}
		finally
		{
			_files.Dispose();
		}
	}

	void HandleScriptMessage(UserContentManager sender, UserContentManager.ScriptMessageReceivedSignalArgs args)
	{
		if (!IsStopping && Uri.TryCreate(_webView.GetUri(), UriKind.Absolute, out var sourceUri) &&
			BaseUri.IsBaseOf(sourceUri) && args.Value.IsString())
		{
			MessageReceived(sourceUri, args.Value.ToString());
		}
	}

	internal void HandleUriScheme(URISchemeRequest request)
	{
		if (request.GetScheme() != Scheme)
		{
			throw new Exception($"Invalid scheme \"{request.GetScheme()}\"");
		}

		// The browser keeps its full URL. The file provider only needs the path.
		var uri = new Uri(request.GetUri()).GetLeftPart(UriPartial.Path);
		var path = request.GetPath();
		var allowFallback = false;
		if (!Path.HasExtension(path) && request.GetHttpMethod() == "GET")
		{
			// WebKit advertises HTML for document navigation, including a full reload.
			using var requestHeaders = request.GetHttpHeaders();
			allowFallback = requestHeaders.GetList("Accept")?.Contains("text/html", StringComparison.OrdinalIgnoreCase) == true;
		}
		if (path == "/")
		{
			uri += _relativeHostPath;
		}

		_logger?.LogDebug($"Fetching \"{uri}\"");

		if (!TryGetResponseContent(uri, allowFallback, out var statusCode, out var statusMessage, out var content, out var headers))
		{
			using var error = GLib.Error.NewLiteral(Gio.Functions.IoErrorQuark(), (int)Gio.IOErrorEnum.NotSupported,
				"The requested URI is outside the app origin.");
			request.FinishError(error);
			return;
		}

		using var responseContent = content;
		using var ms = new MemoryStream();
		responseContent.CopyTo(ms);
		using var bytes = GLib.Bytes.New(ms.GetBuffer().AsSpan(0, (int)ms.Length));
		using var inputStream = Gio.MemoryInputStream.NewFromBytes(bytes);
		using var response = URISchemeResponse.New(inputStream, ms.Length);
		response.SetStatus((uint)statusCode, statusMessage);
		response.SetContentType(headers["Content-Type"]);
		using var httpHeaders = Soup.MessageHeaders.New(Soup.MessageHeadersType.Response);
		foreach (var (name, value) in headers)
		{
			httpHeaders.Append(name, value);
		}
		response.SetHttpHeaders(httpHeaders);
		request.FinishWithResponse(response);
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
		if (IsStopping)
		{
			return;
		}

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
