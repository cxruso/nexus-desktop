# three.js addons (vendored)

From the official npm package `three@0.187.0` (MIT, see `../LICENSE`), tarball sha512
`Qiu7R+Cmh8CstZsY1uJOSWnVlfo7ZtNLV7mF8Jltk3LB3AtDu9cRZlcnRKkAk8Y4z6KKw35z7Y7Urd7jWY8etA==` (matched the registry).
Downloaded with the user's approval on 2026-12-10. Only these two files were taken from the package.

| File | Package path |
| --- | --- |
| `GLTFLoader.js` | `examples/jsm/loaders/GLTFLoader.js` |
| `BufferGeometryUtils.js` | `examples/jsm/utils/BufferGeometryUtils.js` |

Patches (the page's CSP forbids an import map, so bare `'three'` imports cannot resolve):

1. `from 'three'` → `from '../three.module.js'` in both files.
2. GLTFLoader: `../utils/BufferGeometryUtils.js` → `./BufferGeometryUtils.js`.
3. GLTFLoader: the `SkeletonUtils.clone` import is replaced by `node.clone(true)`. It is only used when one node appears
   in several scenes of the same file; plain cloning is correct for unskinned models, which is all the room uses.

## Bloom (added 2026-12-10, user-approved)

From the same verified tarball (no new download), flattened into this folder:
`postprocessing/{EffectComposer,Pass,RenderPass,ShaderPass,MaskPass,UnrealBloomPass,OutputPass}.js` and
`shaders/{CopyShader,LuminosityHighPassShader,OutputShader}.js`.
Patches: `from 'three'` → `from '../three.module.js'`; `'../shaders/X.js'` → `'./X.js'`.

## KTX2 / Basis (added 2026-12-10, user-approved download)

Downloaded with the user's approval from cdn.jsdelivr.net (`three@0.187.0`, the npm package's content); each file's
sha256 matched the jsDelivr package index. 685,171 bytes in all.

| File | Package path |
| --- | --- |
| `KTX2Loader.js` | `examples/jsm/loaders/KTX2Loader.js` |
| `WorkerPool.js` | `examples/jsm/utils/WorkerPool.js` |
| `ktx-parse.module.js` | `examples/jsm/libs/ktx-parse.module.js` |
| `zstddec.module.js` | `examples/jsm/libs/zstddec.module.js` |
| `../basis/basis_transcoder.js` | `examples/jsm/libs/basis/basis_transcoder.js` |
| `../basis/basis_transcoder.wasm` | `examples/jsm/libs/basis/basis_transcoder.wasm` |

Patches, KTX2Loader only: `from 'three'` → `from '../three.module.js'`; `../utils/` and `../libs/` → `./`; the
`../math/ColorSpaces.js` import is replaced by its two constants (`'display-p3'`, `'display-p3-linear'`), which are
only used for textures that declare Display-P3 primaries, rather than downloading a seventh file.

### basis/basis_transcoder.js is patched (D36)

The room's CSP forbids string evaluation. The stock wrapper builds `craftInvokerFunction`'s invokers and
`__emval_get_method_caller`'s callers with `new Function`, so the transcoder never started in its worker. Both are
replaced with closure versions doing the same steps (marked "NexusDesktop patch"). Re-apply when updating the
transcoder: search the file for `newFunc(Function` — there must be no matches.

## Lighting trials (added 2026-12-11, Phase 7, D59)

From the same verified tarball (no new download), flattened into this folder:
`postprocessing/GTAOPass.js`, `shaders/{GTAOShader,PoissonDenoiseShader}.js`, `math/SimplexNoise.js`,
`lights/{RectAreaLightUniformsLib,RectAreaLightTexturesLib}.js`.
Patches: `from 'three'` → `from '../three.module.js'`; `'../shaders/X.js'` and `'../math/X.js'` → `'./X.js'`.
