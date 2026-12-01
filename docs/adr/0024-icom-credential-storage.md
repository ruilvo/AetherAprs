<!--
This file is part of AetherAprs
SPDX-FileCopyrightText: 2026 Rui Oliveira <ruimail24@gmail.com>
SPDX-License-Identifier: CC-BY-SA-4.0
-->

# ADR-0024: Icom credentials through `ISecretProtector`

## Status

Accepted — 2026-11-29

## Context

An Icom network connection needs a username and a password. Both are set on the radio itself and are the same
credentials RS-BA1 uses. They are not optional: the token handshake (ADR-0022) derives a value from them.

The app already has a secret-storage mechanism, used for the APRS-IS passcode:

- `ISecretProtector` with `bool IsProtected(string)`, `string Protect(string)`, `string Unprotect(string)`
  (`AetherAprs/Services/Platform/ISecretProtector.cs`).
- `NullSecretProtector` is registered in core and **throws** rather than storing cleartext — a deliberate
  refusal, not a no-op.
- `AndroidKeystoreSecretProtector` replaces it in `AetherAprs.Android/Application.cs` (`OverrideCoreServices`,
  line 56), using an AES-GCM key held by the Android Keystore in `AndroidKeyStore`.
- `PlaintextSecretProtector` is used only in `DesignData.cs` and tests, with a comment stating it is
  "development and desktop fallback".
- `SecretUnavailableException` models Keystore loss (device restore, cleared lock, corrupt payload), and
  `Data/Ports/PortRegistry.cs` already turns that into a per-port `CredentialsUnavailable` flag so one
  unreadable secret does not fail the whole port list.

The Icom case adds a *second* secret (the password) alongside a non-secret (the username) and, unlike the
APRS-IS passcode, a longer and more sensitive value. It also adds a token obtained at runtime, which must
never be persisted — a token is a session artefact, not configuration.

## Decision

**Reuse `ISecretProtector` and the existing `CredentialsUnavailable` behaviour exactly; persist the password
protected and the username in cleartext; never persist the token.**

Rules:

1. **`IcomSettings.ProtectedPassword` holds the output of `ISecretProtector.Protect`.**
   `IcomSettings.Password` is a transient convenience off the persisted object — the same pattern
   `AprsIsSettings` uses with its passcode. `Clone()` copies the protected form.
2. **The password is protected at write time by the mapper**, not by the settings object, so an in-memory
   `IcomSettings` never carries a cleartext password into a `PortConfig` snapshot handed to a ViewModel.
   `PortRecordMapper` already has a `ToRecord(port, protectedPasscode)` overload for the APRS-IS case; the
   Icom branch follows the same shape.
3. **Keystore loss is a per-port, non-fatal condition.** `SecretUnavailableException` during load sets
   `PortConfig.CredentialsUnavailable` and leaves every other port working, exactly as today. The port shows
   "credentials unavailable — re-enter" and refuses to connect until they are re-entered.
4. **`NullSecretProtector` means the feature is unavailable, not insecure.** On a host without a protector,
   an attempt to save Icom credentials fails with a clear error rather than storing cleartext — the existing
   type already does this and it must not be bypassed by a try/catch that falls through to plaintext.
5. **The username is not a secret.** It is persisted in cleartext, logged never (per `AGENTS.md`, credentials
   of any kind are not logged), and shown in the UI.
6. **The token lives only in the session.** `IcomTokenHandshake` returns a token held by `IcomSession` in
   memory; it is not written to settings, not in the port record, not in diagnostics exports. A token that
   is persisted becomes a stale credential the next maintainer has to reason about.
7. **Credential changes invalidate the token.** Editing user or password closes the session and clears the
   token before the next connect attempt.
8. **Diagnostics redaction.** The port's diagnostics export includes the username (masked) and a boolean for
   whether a password is present, never the password, its protected form, or the token.
9. **A Keystore key rotation must not brick ports.** If `Protect` is called with an already-protected value
   (double protection), the mapper must not double-wrap: `IsProtected` exists to prevent exactly that and
   must be checked on every write path.

## Alternatives considered

- **Persist the password in cleartext.** Rejected outright; the app already refuses to do this for a
  passcode, and it would be a regression in an advertised security property.
- **Persist only the token and never the password.** Would mean the operator re-authenticates whenever the
  token expires, which is frequent, and would make unattended reconnection impossible. Rejected.
- **Persist a hash of the password for comparison.** Useless: the app must *send* the password, not compare
  it, and a one-way hash cannot be replayed to the radio.
- **Store credentials in the Icom radio's own configuration instead** (i.e. rely on the radio remembering the
  client). Does not remove the need to send credentials. Rejected.
- **A separate `IIcomCredentialStore`.** Would duplicate `ISecretProtector`, add a lifetime, and diverge from
  the APRS-IS precedent. Rejected — one secret mechanism is stronger than two.
- **Let the operator choose to store the password unencrypted "for convenience".** A setting whose whole
  purpose is to weaken a security property. Rejected.

## Consequences

- Positive: one secret mechanism for the whole app, already tested (`SecretStorageTests`,
  `PortRegistryCredentialTests`) and already handling Keystore loss gracefully.
- Positive: no new dependencies (Keystore access is via `Android.Security.Keystore`, already used).
- Positive: the token never persists, so a leaked database does not contain a usable session credential.
- Negative: the mapper gains a second credential branch (`AprsIsSettings` and `IcomSettings`), and the
  protect/unprotect logic must be duplicated carefully in both directions. Mitigated by sharing a small
  helper for the "protect unless already protected" check.
- Negative: `IcomSettings.Clone()` must copy the protected password without re-protecting, which is a subtle
  rule; a test asserts a cloned settings object round-trips through the mapper unchanged.
- Negative: an operator loses the password on Keystore loss and must re-enter it on the radio's network
  settings. Unavoidable, and the same as today's APRS-IS behaviour.
- Neutral: no change to `ISecretProtector` itself.

## Revisit if

The Icom integration grows to need a refresh token or a long-lived authorisation that outlives a session —
which would be a genuine reason to persist a protected token, and would need its own ADR because the current
rule is "never persist the token".
