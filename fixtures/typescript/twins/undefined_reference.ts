const thing = object("Thing");
const mesh = thing.add(BoxMesh);
thing.add(MeshRenderer, { Mesh: meshh });
thing.add(ValueCopy<float3>, { Source: mesh.Sise });
