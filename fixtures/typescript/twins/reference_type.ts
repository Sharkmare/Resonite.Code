const thing = object("Thing");
const material = thing.add(PBS_Metallic);
const mesh = thing.add(BoxMesh);
const flag = thing.add(ValueField<bool>);
thing.add(MeshRenderer, { Mesh: material, Materials: [mesh] });
thing.add(ValueCopy<float3>, { Source: flag.Value });
thing.add(DynamicReferenceVariable<Slot>, { VariableName: "Thing/Target", Reference: mesh });
