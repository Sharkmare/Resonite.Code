function Snapped(value: float, step: float): { snapped: float } {
  return { snapped: Round_Float({ N: value / step }) * step };
}

graph("Loose", () => {
  const half = Snapped({ value: 3 });
  const whole = Snapped({ value: 3, step: 1, extra: 2 });
});
