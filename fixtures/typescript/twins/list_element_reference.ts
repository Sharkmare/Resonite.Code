const tabs = object("Tabs");
const tab = tabs.add(Button, { ColorDrivers: [{ NormalColor: colorX(1, 1, 1, 1, sRGB) }] });
tabs.add(BooleanValueDriver<colorX>, { TargetField: tab.ColorDrivers[0].NormalColor });
tabs.add(BooleanValueDriver<colorX>, { TargetField: tab.ColorDrivers[1].NormalColor });
tabs.add(BooleanValueDriver<colorX>, { TargetField: tab.ColorDrivers[0].NormalColour });
tabs.add(BooleanValueDriver<colorX>, { TargetField: tab.BaseColor[0].Value });
tabs.add(BooleanValueDriver<colorX>, { TargetField: tab.ColorDrivers.HighlightColor });
tabs.add(BooleanValueDriver<float>, { TargetField: tab.ColorDrivers[0].PressColor });
tabs.add(BooleanValueDriver<colorX>, { TargetField: tab.ColorDrivers[0].NormalColor });
