three.js **0.187.0** (MIT, see LICENSE), vendored for the 3D office (#105). No npm, no CDN.
Source: https://registry.npmjs.org/three/-/three-0.187.0.tgz (npm integrity
`sha512-Qiu7R+Cmh8CstZsY1uJOSWnVlfo7ZtNLV7mF8Jltk3LB3AtDu9cRZlcnRKkAk8Y4z6KKw35z7Y7Urd7jWY8etA==`), files
`build/three.module.js` + `build/three.core.js` unchanged (0.187 ships no .min builds; `MapStaticAssets` serves them
compressed). Update = replace both files from one new version and change this note.

#123: `addons/` = files from the same tarball's `examples/jsm/`, unchanged, same folders (their relative imports stay
right): `loaders/GLTFLoader.js`, `utils/BufferGeometryUtils.js`, `utils/SkeletonUtils.js`, `libs/meshopt_decoder.module.js`.
They import the bare name `three`: the Office page's import map (`Pages/Admin/Office.cshtml`, section Head) points it
at `three.module.js`. Update = replace these from the same new version.
