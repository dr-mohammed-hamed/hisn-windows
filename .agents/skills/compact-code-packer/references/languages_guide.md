# 🌐 Universal Compact Code Packer - Multi-Stack Technical Reference

This guide details how the **Universal Compact Code Packer** (`compact-code-packer`) parses, cleans, minimizes, and bundles functional source code across different technology stacks and ecosystems.

---

## 1. Supported Ecosystems & File Mappings

| Ecosystem / Stack | Primary Source Extensions | Key Configurations & Manifests | Comments Syntax | Default Import Stripping |
| :--- | :--- | :--- | :--- | :--- |
| **Android / Kotlin** | `.kt` | `AndroidManifest.xml`, `build.gradle.kts`, `settings.gradle.kts`, `proguard-rules.pro` | `//`, `/* ... */` | Drops `import ...` (keeps `import ... as ...`), omits matching `package` |
| **Flutter / Dart** | `.dart` | `pubspec.yaml`, `analysis_options.yaml` | `//`, `/* ... */` | Drops `import '...'`, `export '...'` |
| **TypeScript / JS** | `.ts`, `.tsx`, `.js`, `.jsx`, `.mjs`, `.cjs` | `package.json`, `tsconfig.json` | `//`, `/* ... */` | Drops `import ... from '...'`, single & multiline |
| **Python** | `.py` | `pyproject.toml`, `requirements.txt`, `setup.py` | `#` | Drops `import ...`, `from ... import ...` (single & multiline) |
| **Rust** | `.rs` | `Cargo.toml`, `Cargo.lock` (ignored) | `//`, `/* ... */` | Drops `use ...;` |
| **Go** | `.go` | `go.mod`, `go.sum` | `//`, `/* ... */` | Drops `import (...)` blocks and `import "..."` |
| **Swift / iOS** | `.swift` | `Podfile`, `Package.swift` | `//`, `/* ... */` | Drops `import ...` |
| **C# / .NET** | `.cs` | `*.csproj`, `*.sln` | `//`, `/* ... */` | Drops `using ...;` |
| **C / C++** | `.c`, `.cpp`, `.cc`, `.cxx`, `.h`, `.hpp` | `CMakeLists.txt`, `Makefile` | `//`, `/* ... */` | Retains `#include` by default for structural declarations |
| **Cloud / Rules** | `.rules`, `.sql`, `.sh`, `.bash`, `.ps1` | `firestore.rules`, `Dockerfile` | `#`, `//`, `--` | Preserves rules and queries while stripping comments |

---

## 2. Token-Minimization Techniques

1. **Dominant Prefix Aliasing (`@/`)**:
   - The packer computes the most frequent common directory prefix across project source files (e.g. `app/src/main/java/com/company/app/` or `lib/src/`).
   - Replaces that long prefix with `@/` in the output, saving tens of thousands of redundant path tokens across hundreds of files.

2. **Safe Continuation Line Joining**:
   - Lines that end with dangling syntax tokens (`(`, `[`, `{`, `,`, `&&`, `||`, `?:`, `->`, `=>`, `=`, `.`, `?.`) are cleanly joined with their continuation lines.
   - Reduces newlines and line breaks which consume distinct BPE/SentencePiece tokens.

3. **Indentation & Whitespace Collapsing**:
   - Outside of string literals, consecutive tabs and spaces are collapsed to a single space.
   - All blank lines and leading spaces are removed, presenting dense yet strictly valid code.

4. **Literal & Raw String Safety**:
   - Raw and multiline strings (Kotlin `"""..."""`, Dart `'''...'''`, JS/TS `` `...` ``, Rust `r#"..."#`, Go `` `...` ``, Python `"""..."""`) are preserved character-for-character including inner newlines and spacing.

---

## 3. Exclusions & Junk Pruning

The packer automatically excludes non-functional assets:
- **Binaries & Models**: `.onnx`, `.tflite`, `.bin`, `.pt`, `.safetensors`, `.gguf`, `.jar`, `.apk`
- **Images & Media**: `.png`, `.jpg`, `.webp`, `.svg`, `.mp4`, `.mp3`, `.ttf`, `.woff`
- **Build & Cache Directories**: `build/`, `dist/`, `target/`, `node_modules/`, `venv/`, `.gradle/`, `.cxx/`, `.dart_tool/`, `Pods/`
- **Credentials & Secrets**: `*.keystore`, `*.jks`, `*.p12`, `.secrets/`, `*serviceAccountKey*.json`, `.env*`
- **Tests** (unless `--include-tests` is passed): `test/`, `tests/`, `androidTest/`, `__tests__/`, `spec/`
- **Git Metadata**: Output files match `repomix-output*` and are guaranteed to be ignored in `.gitignore`.
