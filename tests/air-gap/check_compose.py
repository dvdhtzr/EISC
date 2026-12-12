"""Validate the normalized Docker Compose security topology (M0)."""
import json
import sys


def require(condition, message):
    if not condition:
        raise SystemExit(message)


config = json.load(sys.stdin)
networks = config.get("networks", {})
services = config.get("services", {})
require(set(services) == {"web", "worker", "db", "blobs", "ollama"}, "Unexpected service set")
require(set(networks) == {"internal"} and networks["internal"].get("internal") is True,
        "Compose must have one internal-only network")
for name, service in services.items():
    require(set(service.get("networks", {})) == {"internal"}, f"{name}: not internal-only")
    require(not service.get("network_mode"), f"{name}: network_mode bypass")
    require(not service.get("privileged"), f"{name}: privileged mode bypass")
    ports = service.get("ports", [])
    if name == "web":
        require(len(ports) == 1 and ports[0].get("host_ip") == "127.0.0.1"
                and ports[0].get("target") == 8080, "Web port must be localhost-only")
    else:
        require(not ports, f"{name}: unexpected published port")
for name in ("web", "worker"):
    require(str(services[name].get("environment", {}).get("Features__AiEnabled")).lower() == "false",
            f"{name}: AI must default to OFF")
print("Compose topology and AI-OFF defaults passed.")
