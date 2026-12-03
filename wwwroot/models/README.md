`isometric-office.glb`: the floor of the 3D office (Admin › Office, #123).

**"Isometric office" by Companion_Cube**, licensed **CC BY 4.0** (https://creativecommons.org/licenses/by/4.0/).
Source: https://sketchfab.com/3d-models/isometric-office-d31464eed8044190911b221648aca432
The Office page shows the same credit under the model. Changes: compressed only (no edits to the scene). The people and
robots on the page are drawn in code (`wwwroot/js/office.js`), not taken from a model.

Compressed from 19.3 MB to about 3 MB so Azure F1 (165 MB a day out) allows about 50 first visits a day. Dev-only
tool, nothing installed in the project:

```bash
npx @gltf-transform/cli@4.5.1 optimize isometric_office.glb isometric-office.glb \
  --compress meshopt --texture-compress webp --texture-size 1024 \
  --join false --flatten false --instance false --simplify false
```

`--join/--flatten/--instance false` keep the object names. `office.js` places the rooms by coordinates measured from
a top view, so a new model means measuring `AREA` again. Loading it needs the three.js add-ons GLTFLoader and the
meshopt decoder (`wwwroot/lib/three/addons/`, same three.js version).
