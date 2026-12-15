function Countdown(Trigger: impulse): { Done: impulse } {
  when(Trigger, () => {
    Countdown({});
  });
}

function Ping(Trigger: impulse): { Done: impulse } {
  when(Trigger, () => {
    Pong({});
  });
}

function Pong(Trigger: impulse): { Done: impulse } {
  when(Trigger, () => {
    Ping({});
  });
}
