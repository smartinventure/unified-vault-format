# Dart (no demo here)

This repository has no Dart demo: there is no source in this folder, only the package file `pubspec.yaml`.

The native `TitanVault` library can be called from Dart with [`dart:ffi`](https://dart.dev/guides/libraries/c-interop),
like from any other language with a C FFI. The contract is the header
[`../../Bindings/include/titan_vault.h`](../../Bindings/include/titan_vault.h), and
[`../NodeJs/vault-demo.js`](../NodeJs/vault-demo.js) is the reference demo to port. See
[`../README.md`](../README.md) for building the library and for the conventions.
