# Contributing to EgoCue

Use GitHub Issues for bugs and feature proposals. Include a minimal example and the behavior you expected. For a change that spans the vision planner, Unity controller, or motion server, open an issue first so reviewers can discuss its scope.

## Development

Follow the [quick start](README.md#quick-start) to run the demo locally. Keep your VRM in `Assets/LocalAvatar/` and model downloads in `models/`. Keep generated scenes, build output, captured images, logs, and credentials local. Review any excerpts for private information before posting them.

Keep a pull request focused on one change. Describe the effect on users, include the exact test command or in-game instruction, and note any behavior you could not verify. Keep Unity `.meta` files with their corresponding source assets so GUIDs stay stable.

## Validation

Run the release check on the files staged for your commit:

```powershell
python scripts/check_release.py --staged
```

For an unpacked source directory without Git, run `python scripts/check_release.py`. GitHub Actions checks the committed files on pushes and pull requests. The check covers source contents, privacy exclusions, and required documentation. Runtime changes need separate verification in Unity.

Use checks appropriate to the change:

- **Vision and routing.** Test a visible reachable target and an absent or unreachable target. For orbit changes, verify that the character completes the requested number and direction of laps.
- **Motion and retargeting.** Check motion playback and the transition back to idle. For changes to arm pose or alignment, compare the result on the same VRM.
- **Speech.** Check that commands still execute with speech disabled. If the adapter changes, verify WAV playback with a local endpoint.

## Preparing a source release

1. Import an authorized VRM into a clean checkout and generate the demo scene. Check local startup and at least one complete instruction with speech disabled.
2. Review changes to setup instructions and [third-party terms](THIRD_PARTY.md). Run the release check on the exact commit you plan to tag.
3. Summarize user-facing changes, verified Unity and model versions, and known limitations in the GitHub release notes. Use a version tag such as `v0.1.0` for the first published release.

GitHub source releases require no Windows code-signing certificate. For a separate Windows binary release, review the actual bundle's redistribution terms and notices. If signing the binary, use the publisher's Authenticode certificate and keep its private key in the signing environment.
