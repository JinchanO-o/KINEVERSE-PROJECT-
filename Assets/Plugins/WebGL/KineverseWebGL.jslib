mergeInto(LibraryManager.library, {
  Kineverse_OnUnityReady: function () {
    if (window.KineverseWebHost && typeof window.KineverseWebHost.onUnityReady === "function") {
      window.KineverseWebHost.onUnityReady();
    }
  },
  Kineverse_OnStateUpdate: function (jsonPtr) {
    var msg = UTF8ToString(jsonPtr);
    if (window.KineverseWebHost && typeof window.KineverseWebHost.onUnityState === "function") {
      window.KineverseWebHost.onUnityState(msg);
    }
  }
});
