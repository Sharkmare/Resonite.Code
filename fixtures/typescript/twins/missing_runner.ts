graph("Loose", () => {
  when(SecondsTimer({ Interval: 1 }).OnUpdate, () => {
    StartAsyncTask();
  });
  when(FireOnTrue({ Condition: true, OnlyForUser: GetActiveUserSelf() }).OnChanged, () => {
    StartAsyncTask();
  });
});
