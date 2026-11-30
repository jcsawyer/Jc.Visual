# Screenshot bundle format (v1)

A directory contains `manifest.json` and `artifacts/{sha256}.png`. Hashes are lowercase SHA-256 of the original PNG bytes. All artifact names are validated; arbitrary paths are not accepted. PNG limits are 64 MiB and 16 million pixels, checked before allocating decoded pixels.

```json
{
  "schemaVersion": 1,
  "snapshots": [
    {
      "id": "checkout/confirmed",
      "suite": "checkout",
      "environment": {"os": "linux", "architecture": "x64", "profile": "chromium-fonts-v1"},
      "variant": {"width": 800, "height": 600, "scale": 1, "theme": "dark", "culture": "en-GB"},
      "artifact": "REPLACE_WITH_64_CHARACTER_LOWERCASE_SHA256",
      "width": 800,
      "height": 600,
      "policy": {"channelTolerance": 0, "maxChangedPixelRatio": 0}
    }
  ]
}
```

`variant.width`/`height` describe the logical viewport; snapshot `width`/`height` describe actual image pixels. Both are recorded. Identity comprises ID, suite, environment and variant, not the PNG dimensions, policy or artifact hash. Changing a viewport intentionally produces a new variant; unexpected pixel-size changes for the same identity fail comparison.

The `key` in results is computed by the .NET core, not supplied by producers. Producers should use explicit IDs and the variant/environment fields rather than replicating the core's key serialization. Use returned keys in approval requests.

Parallel capture workers can append one `CaptureBundle` document containing a single entry to `snapshots/{key}.json`. The .NET helper writes these atomically and rejects duplicate identities. Readers also accept a root manifest; entries across all files must be distinct. Temporary files are ignored, malformed entries make the run erroneous, and valid partial captures remain reviewable. Do not combine a manifest and worker documents that contain the same snapshots.

Use `CaptureFiles.WriteAsync` for a .NET producer or emit this directory layout from another language, then run:

```sh
jcv ingest ./capture-bundle --project checkout --channel main
```

The CLI creates/pins the run baseline before reading the bundle. The future remote protocol creates the run before capture and uploads artifacts before completing it. See [remote-api.md](remote-api.md).
