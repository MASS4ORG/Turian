# Release packaging and the update feed

## Install layout

Turian ships the Gaya host with the Turian Studio and CLI launchers. Extract a portable zip into an empty folder. Run the launchers in `Gaya/` or add that directory to `PATH`. Windows Setup installs for the current user under `%LOCALAPPDATA%\Programs\Turian\Gaya` by default and sets up `PATH` and the Start menu. Debian packages use `/usr/lib/turian/Gaya` and provide wrappers in `/usr/bin`.

```text
Gaya/
  turian-cli[.exe]
  turian-studio[.exe]
  current
  install.json
  5.19.0/
    turian-cli[.exe]
    turian-studio[.exe]
    lib/
```

`current` contains one three-part release version followed by LF. The launcher also accepts CRLF or a missing final newline. It resolves the version relative to `Gaya/` and forwards its arguments and exit code. A fresh archive contains one version. Setup installs a new version alongside existing versions and replaces `current` after the version directory is in place. `apt` and `dpkg` manage installed package versions and run the Debian script that writes `current`.

`install.json` contains one `method` field. The zip includes `{"method":"zip"}`, Setup writes `{"method":"setup"}`, and Debian's `postinst` writes `{"method":"deb"}`. The contract reserves `flatpak`, `winget`, and `checkout`. A source checkout can omit the marker.

`Gaya-<version>-<rid>.zip` holds the Gaya application alone, with the .NET runtime inside, in a `Gaya-<version>/` folder. It has no install pointer and the update feed does not list it.

## Manifest v1

`./build.sh PublishUpdateManifest` creates `.artifacts/dist/stable.json` from the portable zips already in `.artifacts/dist`. Use `--channel beta` for beta. The default RIDs are `linux-x64` and `win-x64`. Use `--update-rids linux-x64 win-x64 osx-x64` to include a macOS archive. A missing requested zip fails the target. Setup and Debian packages are first-install assets.

The [v1 fixture](../.nuke/fixtures/update-manifest-v1.json) pins the fields and types. `releasedAt` is the UTC timestamp of the release commit. Compare `version` and `minVersion` using SemVer precedence. The minimum defaults to the second preceding reachable release tag, or the oldest available preceding tag if fewer exist. Use `--min-version` for a compatibility break and keep that floor until the default catches up. Readers must reject unsupported `schemaVersion` values and tolerate additional fields in supported versions.

Each artifact has an HTTPS `url`, its byte `size`, and a lowercase hexadecimal `sha256`. The optional artifact `signature`, when present, is standard Base64 for a raw 64-byte Ed25519 signature over the archive bytes. This pipeline signs the manifest and uses its SHA-256 values to authenticate the archives. The detached `manifest.json.sig` is standard Base64 for a raw 64-byte Ed25519 signature over the exact UTF-8 JSON bytes, including the final newline.

## Signing and publication

The GitHub tag workflow signs the update manifest and attaches it to the same GitHub release as the archives and installers. Every build embeds the [public key](../Gaya/Gaya.Host/Resources/update-public-key.txt) as `Gaya.Host.UpdatePublicKey` in `Gaya.Host.dll`. The signer verifies against that key before publication and checks any configured public key for a match.

| Setting | Value |
| --- | --- |
| `GAYA_UPDATE_SIGNING_KEY` secret | Base64 of an Ed25519 PKCS#8 DER private key |
| `GAYA_UPDATE_PUBLIC_KEY` variable | Published copy of the matching Ed25519 SubjectPublicKeyInfo DER public key in Base64 |
| `GAYA_UPDATE_MIN_VERSION` variable | Optional compatibility floor |

The Turian release public key in Base64 is below. The matching private key is stored in the official repository's GitHub Actions secret.

```text
MCowBQYDK2VwAyEAsysR6kTDLcQnp3sZ9CEI22y1jV7wwCVtWyOJcHUxzX0=
```

For local verification, install OpenSSL 3 and run the command below from the repository. Put the detached signature beside the manifest as `stable.json.sig`. For a manifest fetched through the latest link, obtain the signature from the corresponding versioned release. Use the same versioned release for both files. Two separate requests through the latest link can resolve to different releases during publication.

```sh
./build.sh VerifyUpdateManifest --update-manifest-file /path/to/stable.json
```

GitHub Releases serves these paths under `https://github.com/MASS4ORG/Turian/`.

```text
releases/download/v<version>/Turian-<version>-<rid>.zip
releases/download/v<version>/Turian-<version>-<rid>.zip.sha256
releases/download/v<version>/stable.json
releases/download/v<version>/stable.json.sig
releases/latest/download/stable.json
```

The release job stages all files on a draft and downloads every stored asset to compare its size and SHA-256 with the local file. A successful verification allows one GitHub API operation to publish the draft and mark it as latest. A failed check leaves the previous stable release available. A beta release carries `beta.json` and `beta.json.sig` and publishes as a GitHub prerelease. The latest link serves stable. [GitHub release links](https://docs.github.com/en/repositories/releasing-projects-on-github/linking-to-releases), [GitHub Releases API](https://docs.github.com/en/rest/releases/releases).

The repository keeps **Immutable releases** off during the rollout. The workflow treats every published release as write-once. A retry of a published tag compares the existing assets with the local files and succeeds only when they match. GitHub still lets people with repository write access edit the release assets or move the tag. Publish fixes under a new version so each version continues to identify the same bytes. The workflow uses its existing `GITHUB_TOKEN` with `contents: write`. [GitHub immutable releases](https://docs.github.com/en/code-security/concepts/supply-chain-security/immutable-releases).

In Actions, select **Re-run failed jobs** to resume the release job with its original build artifacts. A fresh dispatch starts a new attempt, and **Re-run all jobs** rebuilds the archives. For a manual retry, use `PublishUpdateRelease --resume-update-release` with the original signed manifest and build artifacts. A retry can replace a corrupt portable archive or checksum on a draft using the bytes specified by the same signed manifest. Publish a changed build under a new version. GitHub Actions queues the release jobs, and the publisher rejects attempts to lower the stable version or compatibility floor. `./build.sh TestUpdateRelease` exercises these rules using a dry-run store.
