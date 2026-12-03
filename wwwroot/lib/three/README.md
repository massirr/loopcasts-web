three.js **0.187.0** (MIT, see LICENSE), vendored for Admin › Office (#105, the swimlane board since #129). No npm, no CDN.
Source: https://registry.npmjs.org/three/-/three-0.187.0.tgz (npm integrity
`sha512-Qiu7R+Cmh8CstZsY1uJOSWnVlfo7ZtNLV7mF8Jltk3LB3AtDu9cRZlcnRKkAk8Y4z6KKw35z7Y7Urd7jWY8etA==`), files
`build/three.module.js` + `build/three.core.js` unchanged (0.187 ships no .min builds; `MapStaticAssets` serves them
compressed). Update = replace both files from one new version and change this note.

No add-ons: #123's GLTFLoader and meshopt decoder (`addons/`) went with the office model in #129. The Office page
imports `three.module.js` by its path, so it needs no import map.
