// Files written to Application.persistentDataPath reach IndexedDB only when the file system is
// synced. Unity syncs on its own when the page sets autoSyncPersistentDataPath.
mergeInto(LibraryManager.library, {
  ToabaFlushFiles: function () {
    if (Module.autoSyncPersistentDataPath) return;
    if (typeof IDBFS !== 'undefined' && IDBFS.queuePersist && Module.__unityIdbfsMount) {
      IDBFS.queuePersist(Module.__unityIdbfsMount.mount);
      return;
    }
    FS.syncfs(false, function (error) {
      if (error) console.warn('Toaba: files could not be saved to IndexedDB: ' + error);
    });
  },
});
