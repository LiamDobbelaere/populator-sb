//
// Spawning and cleanup. The player who plans sends the plan to the host in chunks; only the host
// creates networked objects. The host keeps every batch it spawned, so a populate can be undone,
// cleared per layer, or cleared completely.
//
// The host side lives on PopulatorHost, a hidden networked component the host adds to each scene:
// its [Rpc.Host] methods are how players reach the host, and its broadcast tells everyone what's alive.
//

/// <summary>
/// One spawn as it travels to the host.
/// </summary>
public sealed class PopulatorSpawnMsg
{
	public string I { get; set; }
	public float X { get; set; }
	public float Y { get; set; }
	public float Z { get; set; }
	public float W { get; set; }
	public string L { get; set; }
	public bool F { get; set; }
	public bool G { get; set; }
}

/// <summary>
/// What the host has spawned, sent to everyone when it changes.
/// </summary>
public sealed class PopulatorHostStatus
{
	public int Total { get; set; }
	public int Queued { get; set; }
	public List<PopulatorBatchSummary> Batches { get; set; } = new List<PopulatorBatchSummary>();
	public Dictionary<string, int> Layers { get; set; } = new Dictionary<string, int>();
}

public sealed class PopulatorBatchSummary
{
	public int Id { get; set; }
	public string Label { get; set; }
	public int Count { get; set; }

	/// <summary>How many spawns the plan had.</summary>
	public int Total { get; set; }

	/// <summary>How many have been handled so far.</summary>
	public int Processed { get; set; }

	/// <summary>True until every spawn in the plan has been handled.</summary>
	public bool Spawning { get; set; }
}

/// <summary>
/// Something a batch spawned, and the layer it came from.
/// </summary>
public sealed class PopulatorBatchObject
{
	public string Layer { get; set; }
	public GameObject Object { get; set; }
}

/// <summary>
/// One populate request, as the host remembers it.
/// </summary>
public sealed class PopulatorBatch
{
	public int Id { get; set; }
	public string Key { get; set; }
	public string Label { get; set; }
	public List<PopulatorBatchObject> Objects { get; set; } = new List<PopulatorBatchObject>();

	/// <summary>Who asked for it, to tell them when it's done.</summary>
	public Connection Caller { get; set; }

	/// <summary>How many spawns the whole plan has, across all its chunks.</summary>
	public int Total { get; set; }

	/// <summary>Spawns handled so far, whether they worked or not.</summary>
	public int Processed { get; set; }

	/// <summary>Spawns that produced something.</summary>
	public int Spawned { get; set; }

	public float Started { get; set; }
	public bool Announced { get; set; }
}

/// <summary>
/// A spawn waiting in the host's queue.
/// </summary>
public sealed class PopulatorJob
{
	public PopulatorBatch Batch { get; set; }
	public Connection Caller { get; set; }
	public PopulatorSpawnMsg Spawn { get; set; }
	public bool Succeeded { get; set; }
	public bool Finished { get; set; }
}

/// <summary>
/// A spawn that didn't finish in the frame it started.
/// </summary>
public sealed class PopulatorPendingSpawn
{
	public PopulatorJob Job { get; set; }
	public Task Spawning { get; set; }
}

/// <summary>
/// The host's end of the populator: receives plans, spawns them a few per frame, and removes them again.
/// </summary>
[Title( "Populator Host" ), Icon( "forest" )]
public sealed class PopulatorHost : Component, ICleanupEvents
{
	/// <summary>
	/// Every populated object gets this tag, so Clear all finds them even if the batch list is lost.
	/// </summary>
	public const string Tag = "populated";



	List<PopulatorBatch> _batches = new List<PopulatorBatch>();
	Queue<PopulatorJob> _queue = new Queue<PopulatorJob>();
	Dictionary<string, ISpawner> _ready = new Dictionary<string, ISpawner>();
	Dictionary<string, System.Threading.Tasks.Task> _loading = new Dictionary<string, System.Threading.Tasks.Task>();
	HashSet<string> _failed = new HashSet<string>();
	int _nextBatchId = 1;
	List<PopulatorPendingSpawn> _pending = new List<PopulatorPendingSpawn>();
	bool _statusDirty = true;
	RealTimeSince _sinceStatus;

	static bool Allowed( Connection caller )
	{
		return caller == null || caller.IsHost || Permissions.Has( caller, Permissions.Admin );
	}

	/// <summary>
	/// Queues a chunk of a plan. Chunks with the same key make up one batch of <paramref name="total"/> spawns.
	/// </summary>
	[Rpc.Host]
	public void RpcSpawnChunk( string key, string label, int total, string json )
	{
		var caller = Rpc.Caller ?? Connection.Local;
		if ( !Allowed( caller ) ) return;

		var items = Json.Deserialize<List<PopulatorSpawnMsg>>( json );
		if ( items == null ) return;

		PopulatorBatch batch = null;
		foreach ( var b in _batches )
			if ( b.Key == key ) batch = b;

		if ( batch == null )
		{
			batch = new PopulatorBatch();
			batch.Id = _nextBatchId++;
			batch.Key = key;
			batch.Label = label;
			batch.Caller = caller;
			batch.Total = total;
			batch.Started = RealTime.Now;
			_batches.Add( batch );
		}

		foreach ( var item in items )
		{
			// Start loading every spawner up front, in parallel, so the queue rarely waits on one.
			if ( !string.IsNullOrEmpty( item.I ) ) SpawnerReady( item.I );

			var job = new PopulatorJob();
			job.Batch = batch;
			job.Caller = caller;
			job.Spawn = item;
			_queue.Enqueue( job );
		}

		_statusDirty = true;
	}

	/// <summary>
	/// 0 removes everything populated, 1 the last batch, 2 one layer.
	/// </summary>
	[Rpc.Host]
	public void RpcClear( int mode, string layer )
	{
		var caller = Rpc.Caller ?? Connection.Local;
		if ( !Allowed( caller ) ) return;

		var removed = 0;

		if ( mode == 0 )
		{
			_queue.Clear();

			foreach ( var batch in _batches )
				foreach ( var o in batch.Objects )
					if ( DestroyObject( o.Object ) ) removed++;

			_batches.Clear();

			// Anything tagged that the batch list lost track of, after a hotload or a reload.
			foreach ( var go in Scene.FindAllWithTag( Tag ).ToList() )
				if ( DestroyObject( go ) ) removed++;
		}
		else if ( mode == 1 )
		{
			if ( _batches.Count > 0 )
			{
				var last = _batches[_batches.Count - 1];
				KeepQueued( null, last );
				foreach ( var o in last.Objects )
					if ( DestroyObject( o.Object ) ) removed++;
				_batches.Remove( last );
			}
		}
		else if ( mode == 2 && layer != null )
		{
			KeepQueued( layer, null );
			foreach ( var batch in _batches )
			{
				foreach ( var o in batch.Objects )
					if ( o.Layer == layer && DestroyObject( o.Object ) ) removed++;
				Predicate<PopulatorBatchObject> inLayer = x => x.Layer == layer;
				batch.Objects.RemoveAll( inLayer );
			}
		}

		if ( caller != null && removed > 0 )
			Sandbox.UI.Notices.SendNotice( caller, "cleaning_services", Color.White, $"Populator removed {removed} object(s)", 3f );

		_statusDirty = true;
		SendStatus();
	}

	/// <summary>
	/// Drops queued spawns from a layer or a batch.
	/// </summary>
	void KeepQueued( string dropLayer, PopulatorBatch dropBatch )
	{
		var keep = new List<PopulatorJob>();
		foreach ( var j in _queue )
		{
			if ( dropLayer != null && j.Spawn.L == dropLayer ) continue;
			if ( dropBatch != null && j.Batch == dropBatch ) continue;
			keep.Add( j );
		}

		_queue.Clear();
		foreach ( var j in keep ) _queue.Enqueue( j );
	}

	static bool DestroyObject( GameObject go )
	{
		if ( !go.IsValid() ) return false;
		go.Destroy();
		return true;
	}

	/// <summary>
	/// Tells everyone what's alive.
	/// </summary>
	[Rpc.Broadcast( NetFlags.HostOnly )]
	public void RpcStatus( string json )
	{
		var status = Json.Deserialize<PopulatorHostStatus>( json );
		if ( status == null ) return;

		Populator.Local.Status = status;
		Populator.Local.StatusVersion++;
	}

	/// <summary>
	/// How long the host may spend spawning each frame, in milliseconds.
	/// </summary>
	const double FrameBudgetMs = 6.0;

	protected override void OnUpdate()
	{
		if ( IsProxy ) return;

		CollectPending();
		Pump();

		if ( _statusDirty && _sinceStatus > 0.25f )
			SendStatus();
	}

	/// <summary>
	/// Starts spawns from the queue until this frame's time budget is spent. Scripts can't read a task's
	/// result without awaiting it, and an await resumes a frame later, so instead of one spawn at a time
	/// many start each frame: the cloning happens right away, inside the budget, and only the bookkeeping
	/// for all of them waits until the next frame.
	/// </summary>
	void Pump()
	{
		if ( _queue.Count == 0 ) return;

		var clock = System.Diagnostics.Stopwatch.StartNew();

		while ( _queue.Count > 0 && clock.Elapsed.TotalMilliseconds < FrameBudgetMs )
		{
			var job = _queue.Peek();
			var ident = job.Spawn.I;

			if ( string.IsNullOrEmpty( ident ) || _failed.Contains( ident ) )
			{
				_queue.Dequeue();
				FinishJob( job );
				continue;
			}

			// Its spawner is still loading (a cloud package, a mount): wait for it, keeping the order.
			if ( !SpawnerReady( ident ) ) return;

			_queue.Dequeue();
			_statusDirty = true;

			var spawner = _ready[ident];
			if ( spawner == null )
			{
				if ( _failed.Add( ident ) ) Log.Warning( $"Populator: can't spawn '{ident}', skipping it." );
				FinishJob( job );
				continue;
			}

			var pending = new PopulatorPendingSpawn();
			pending.Job = job;

			try
			{
				pending.Spawning = SpawnTracked( spawner, job );
			}
			catch ( Exception e )
			{
				Log.Warning( $"Populator: spawning '{ident}' failed: {e.Message}" );
				FinishJob( job );
				continue;
			}

			_pending.Add( pending );
		}
	}

	/// <summary>
	/// Spawns one thing and records it. Everything up to the await runs immediately.
	/// </summary>
	async Task SpawnTracked( ISpawner spawner, PopulatorJob job )
	{
		// The sandbox spawners need a player to own what they spawn.
		var player = Player.FindForConnection( job.Caller );
		if ( !player.IsValid() ) player = Player.FindLocalPlayer();
		if ( !player.IsValid() ) player = Scene.GetAllComponents<Player>().FirstOrDefault();

		if ( player.IsValid() )
		{
			var position = new Vector3( job.Spawn.X, job.Spawn.Y, job.Spawn.Z );
			var transform = new Transform( position, Rotation.FromYaw( job.Spawn.W ) );

			Task<List<GameObject>> spawning = spawner.Spawn( transform, player );
			var objects = await spawning;
			Collect( job, objects );
		}

		FinishJob( job );
	}

	/// <summary>
	/// Catches spawns that threw after they started, so their batch can still finish.
	/// </summary>
	void CollectPending()
	{
		for ( int i = _pending.Count - 1; i >= 0; i-- )
		{
			var pending = _pending[i];
			if ( !pending.Spawning.IsCompleted ) continue;

			_pending.RemoveAt( i );

			if ( pending.Spawning.IsFaulted )
			{
				Log.Warning( $"Populator: spawning '{pending.Job.Spawn.I}' failed: {pending.Spawning.Exception?.InnerException?.Message}" );
				FinishJob( pending.Job );
			}
		}
	}

	/// <summary>
	/// Tags what a spawn produced and records it in its batch. If the batch was undone or cleared while
	/// this was spawning, it's removed straight away instead.
	/// </summary>
	void Collect( PopulatorJob job, List<GameObject> objects )
	{
		if ( objects == null ) return;

		var keep = _batches.Contains( job.Batch );

		foreach ( var go in objects )
		{
			if ( !go.IsValid() ) continue;

			if ( !keep )
			{
				go.Destroy();
				continue;
			}

			go.Tags.Add( Tag );

			// The entity spawner nudges things sideways to a clear spot without dropping them back
			// down, so a gravity-less pickup can end up hanging off a ledge. Lower it onto the floor.
			if ( job.Spawn.G ) SettleOnFloor( go );

			if ( job.Spawn.F )
				foreach ( var body in go.GetComponentsInChildren<Rigidbody>( true ) )
					body.MotionEnabled = false;

			job.Succeeded = true;

			var record = new PopulatorBatchObject();
			record.Layer = job.Spawn.L;
			record.Object = go;
			job.Batch.Objects.Add( record );
		}
	}

	/// <summary>
	/// Moves an object straight down until its bottom rests on the floor below it.
	/// </summary>
	void SettleOnFloor( GameObject go )
	{
		var bounds = go.GetBounds();
		var from = bounds.Center.WithZ( bounds.Mins.z + 2f );
		var to = bounds.Center.WithZ( bounds.Mins.z - 4000f );
		var tr = Scene.Trace.Ray( from, to ).IgnoreGameObjectHierarchy( go ).IgnoreDynamic().WithoutTags( "trigger" ).Run();
		if ( !tr.Hit ) return;

		var gap = bounds.Mins.z - tr.HitPosition.z;
		if ( gap > 1f ) go.WorldPosition = go.WorldPosition - Vector3.Up * gap;
	}

	/// <summary>
	/// Counts a handled spawn, and tells the player who populated once their whole plan is through.
	/// </summary>
	void FinishJob( PopulatorJob job )
	{
		if ( job.Finished ) return;
		job.Finished = true;

		var batch = job.Batch;
		batch.Processed++;
		if ( job.Succeeded ) batch.Spawned++;
		_statusDirty = true;

		if ( batch.Announced || batch.Total <= 0 || batch.Processed < batch.Total ) return;
		batch.Announced = true;

		var seconds = (RealTime.Now - batch.Started).ToString( "0.0" );
		var failed = batch.Total - batch.Spawned;
		var text = $"Done: populated {batch.Spawned} for \"{batch.Label}\" in {seconds}s";
		if ( failed > 0 ) text += $" ({failed} couldn't spawn, see the console)";

		var color = failed > 0 ? Color.Yellow : Color.White;
		var icon = failed > 0 ? "warning" : "check_circle";

		if ( batch.Caller != null ) Sandbox.UI.Notices.SendNotice( batch.Caller, icon, color, text, 6f );
		Log.Info( "Populator: " + text );
		SendStatus();
	}

	/// <summary>
	/// True once the spawner for this ident has finished loading (successfully or not). Starts loading it
	/// the first time it's asked about.
	/// </summary>
	bool SpawnerReady( string ident )
	{
		if ( _ready.ContainsKey( ident ) ) return true;

		System.Threading.Tasks.Task loading;
		if ( !_loading.TryGetValue( ident, out loading ) )
		{
			_loading[ident] = LoadSpawner( ident );
			return false;
		}

		// A load that threw counts as "can't spawn this".
		if ( loading.IsFaulted )
		{
			_ready[ident] = null;
			return true;
		}

		return false;
	}

	async Task LoadSpawner( string ident )
	{
		Task<ISpawner> create = CreateSpawner( ident );
		var spawner = await create;
		_ready[ident] = spawner;
	}

	static async Task<ISpawner> CreateSpawner( string ident )
	{
		var parsed = Sandbox.SpawnlistItem.ParseIdent( ident );
		var type = parsed.Item1;
		var path = parsed.Item2;
		if ( string.IsNullOrEmpty( type ) || string.IsNullOrEmpty( path ) ) return null;

		Task<string> resolve = ISpawnerExtensions.ResolveMetadata( type, path );
		var metadata = await resolve;
		var spawner = ISpawnerExtensions.Create( type, path, parsed.Item3, metadata );
		if ( spawner == null ) return null;

		Task<bool> loading = spawner.Loading;
		var loaded = await loading;
		return loaded ? spawner : null;
	}

	/// <summary>
	/// Counts what's alive and broadcasts it.
	/// </summary>
	public void SendStatus()
	{
		if ( IsProxy ) return;

		_statusDirty = false;
		_sinceStatus = 0;

		Predicate<PopulatorBatchObject> gone = x => !x.Object.IsValid();
		foreach ( var batch in _batches )
			batch.Objects.RemoveAll( gone );

		// A batch still spawning stays, even if nothing has arrived yet.
		Predicate<PopulatorBatch> empty = x => x.Objects.Count == 0 && (x.Announced || x.Total <= 0);
		_batches.RemoveAll( empty );

		var status = new PopulatorHostStatus();
		status.Queued = _queue.Count;

		foreach ( var batch in _batches )
		{
			var info = new PopulatorBatchSummary();
			info.Id = batch.Id;
			info.Label = batch.Label;
			info.Count = batch.Objects.Count;
			info.Total = batch.Total;
			info.Processed = batch.Processed;
			info.Spawning = !batch.Announced && batch.Total > 0;
			status.Batches.Add( info );
			status.Total += info.Count;

			foreach ( var o in batch.Objects )
			{
				var name = o.Layer ?? "";
				status.Layers[name] = (status.Layers.ContainsKey( name ) ? status.Layers[name] : 0) + 1;
			}
		}

		RpcStatus( Json.Serialize( status ) );
	}

	/// <summary>
	/// The sandbox's map cleanup removes everything players spawned: keep this object, count again after.
	/// </summary>
	public void OnCleaningUp( CleanupEvent e )
	{
		if ( e.Objects != null ) e.Objects.Remove( GameObject );
	}

	public void OnCleanup( int removed, int restored )
	{
		_statusDirty = true;
	}
}

/// <summary>
/// How players reach the host, and the console commands.
/// </summary>
public static class PopulatorNet
{
	const int ChunkSize = 64;

	public static PopulatorHost Host()
	{
		var scene = Game.ActiveScene;
		if ( !scene.IsValid() ) return null;
		return scene.GetAllComponents<PopulatorHost>().FirstOrDefault();
	}

	/// <summary>
	/// The host adds the populator's networked object to a scene that doesn't have one yet.
	/// </summary>
	public static void EnsureHost( Scene scene )
	{
		if ( Networking.IsActive && !Networking.IsHost ) return;
		if ( scene.GetAllComponents<PopulatorHost>().Any() ) return;

		var go = new GameObject( true, "Populator" );
		go.Flags = go.Flags | GameObjectFlags.NotSaved | GameObjectFlags.Hidden;
		go.AddComponent<PopulatorHost>();
		go.NetworkMode = NetworkMode.Object;
		go.NetworkSpawn();
	}

	/// <summary>
	/// Sends a plan to the host to spawn. Returns false when there's nothing to send or no host yet.
	/// </summary>
	public static bool RequestPopulate( PopulatePlan plan )
	{
		var host = Host();
		if ( host == null || plan == null || plan.Spawns.Count == 0 ) return false;

		var key = Guid.NewGuid().ToString( "N" );
		var chunk = new List<PopulatorSpawnMsg>();

		foreach ( var s in plan.Spawns )
		{
			var layer = plan.Layers[s.Layer];

			var item = new PopulatorSpawnMsg();
			item.I = s.Ident;
			item.X = s.Position.x;
			item.Y = s.Position.y;
			item.Z = s.Position.z;
			item.W = s.Yaw;
			item.L = layer.Name;
			item.F = layer.Freeze;
			item.G = layer.Settle;
			chunk.Add( item );

			if ( chunk.Count >= ChunkSize )
			{
				host.RpcSpawnChunk( key, plan.PresetName ?? "Populate", plan.Spawns.Count, Json.Serialize( chunk ) );
				chunk = new List<PopulatorSpawnMsg>();
			}
		}

		if ( chunk.Count > 0 )
			host.RpcSpawnChunk( key, plan.PresetName ?? "Populate", plan.Spawns.Count, Json.Serialize( chunk ) );

		return true;
	}

	public static void RequestUndoLast()
	{
		var host = Host();
		if ( host != null ) host.RpcClear( 1, null );
	}

	public static void RequestClearLayer( string layer )
	{
		var host = Host();
		if ( host != null ) host.RpcClear( 2, layer );
	}

	public static void RequestClearAll()
	{
		var host = Host();
		if ( host != null ) host.RpcClear( 0, null );
	}

}