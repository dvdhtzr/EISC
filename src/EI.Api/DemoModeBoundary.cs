using System.Net;

namespace EI.Api;

// Demo Mode removes HTTPS, client certificates and session
// authentication. It must therefore never be reachable from
// another computer or be labelled as anything but synthetic.
internal static class DemoModeBoundary
{
    internal static void RequireLocalSynthetic(
        IConfiguration configuration)
    {
        if (!IPAddress.TryParse(
                configuration["Api:BindAddress"],
                out var bindAddress) ||
            !bindAddress.Equals(IPAddress.Loopback))
        {
            throw new InvalidOperationException(
                "Demo Mode requires Api:BindAddress=127.0.0.1.");
        }

        // Kestrel adds endpoints from this section to the
        // listener that ApiHost configures explicitly.
        if (configuration.GetSection("Kestrel:Endpoints")
            .GetChildren().Any())
        {
            throw new InvalidOperationException(
                "Demo Mode does not allow Kestrel:Endpoints.");
        }

        if (!Uri.TryCreate(
                configuration["BrowserAuth:Origin"],
                UriKind.Absolute,
                out var origin) ||
            origin.Scheme != Uri.UriSchemeHttp ||
            !origin.IsLoopback)
        {
            throw new InvalidOperationException(
                "Demo Mode requires a loopback HTTP " +
                "BrowserAuth:Origin.");
        }

        if (configuration["BrowserAuth:DataMode"] != "synthetic")
        {
            throw new InvalidOperationException(
                "Demo Mode requires " +
                "BrowserAuth:DataMode=synthetic.");
        }
    }
}
