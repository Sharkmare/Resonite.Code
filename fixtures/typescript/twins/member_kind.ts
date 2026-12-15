const thing = object("Thing");
const mesh = thing.add(BoxMesh);
thing.add(MeshRenderer, { Mesh: 3 });
thing.add(BoxCollider, { Size: mesh });
