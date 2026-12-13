//
// The local player's planning actions (plan, reroll, populate) and the scene system that draws the
// preview: a coloured pin per planned spawn, and optionally a density heat grid.
//

/// <summary>
/// One square of the density grid.
/// </summary>
public sealed class PopulatorGridCell
{
	public Vector3 Center { get; set; }
	public int Count { get; set; }
	public Color Color { get; set; }
}

/// <summary>
/// Planning actions shared by the menu page, console commands and preview.
/// </summary>
public static class PopulatorState
{
	public static bool ShowPreview() => PopulatorStore.Library().ShowPreview;

	public static void SetShowPreview( bool value )
	{
		PopulatorStore.Library().ShowPreview = value;
		PopulatorStore.Save();
	}

	public static bool ShowDensityGrid() => PopulatorStore.Library().ShowDensityGrid;

	public static void SetShowDensityGrid( bool value )
	{
		PopulatorStore.Library().ShowDensityGrid = value;
		Populator.Local.Grid = null;
		PopulatorStore.Save();
	}

	public static bool XRay() => PopulatorStore.Library().XRay;

	public static void SetXRay( bool value )
	{
		PopulatorStore.Library().XRay = value;
		PopulatorStore.Save();
	}

	public static float GridSize() => Math.Clamp( PopulatorStore.Library().GridSize, 128f, 8192f );

	public static void SetGridSize( float value )
	{
		PopulatorStore.Library().GridSize = Math.Clamp( value, 128f, 8192f );
		Populator.Local.Grid = null;
		PopulatorStore.Save();
	}

	public static bool IsForActiveScene( PopulatePlan plan )
	{
		var scene = Game.ActiveScene;
		return plan != null && scene.IsValid() && plan.SceneId == scene.Id;
	}

	public static bool IsPlanning()
	{
		return Populator.Local.Job != null;
	}

	/// <summary>
	/// True when the preview no longer matches the selected preset or the map.
	/// </summary>
	public static bool IsStale()
	{
		var plan = Populator.Local.Preview;
		if ( plan == null || !IsForActiveScene( plan ) ) return true;
		return plan.ConfigHash != PopulatorPlanner.HashConfig( PopulatorStore.Current() );
	}

	/// <summary>
	/// Starts planning the selected preset, replacing a plan that's still being made.
	/// </summary>
	public static void StartPlan()
	{
		var scene = Game.ActiveScene;
		if ( !scene.IsValid() ) return;

		var populate = Populator.Local.Job != null && Populator.Local.Job.Populate;
		var preset = PopulatorStore.Clone( PopulatorStore.Current() );
		var job = PopulatorPlanner.Start( scene, preset, GetOrigin( scene ) );
		job.Populate = populate;

		Populator.Local.Job = job;
		Populator.Local.PlanVersion++;
	}

	/// <summary>
	/// Plans if the preview is out of date, then sends it to the host to spawn.
	/// </summary>
	public static void StartPopulate()
	{
		if ( Populator.Local.Job == null && IsStale() ) StartPlan();

		var job = Populator.Local.Job;
		if ( job != null )
		{
			job.Populate = true;
			return;
		}

		SendPreview();
	}

	/// <summary>
	/// Moves the plan being made along. The preview system calls this every frame.
	/// </summary>
	public static void TickPlanning()
	{
		var job = Populator.Local.Job;
		if ( job == null ) return;

		if ( !job.Scene.IsValid() || job.Scene != Game.ActiveScene )
		{
			Populator.Local.Job = null;
			return;
		}

		if ( job.PrepareTask != null && job.PrepareTask.IsFaulted )
		{
			Log.Warning( $"Populator: planning failed: {job.PrepareTask.Exception}" );
			Populator.Local.Job = null;
			Populator.Local.PlanVersion++;
			return;
		}

		if ( !PopulatorPlanner.Step( job, 3000 ) ) return;

		Populator.Local.Job = null;
		Populator.Local.Preview = job.Plan;
		Populator.Local.Grid = null;
		Populator.Local.PlanVersion++;

		if ( job.Populate ) SendPreview();
	}

	static void SendPreview()
	{
		var plan = Populator.Local.Preview;
		if ( plan == null ) return;

		if ( plan.Spawns.Count == 0 )
		{
			Sandbox.UI.Notices.AddNotice( "warning", Color.Yellow, "Nothing to populate: the plan is empty.", 4f );
			return;
		}

		if ( !PopulatorNet.RequestPopulate( plan ) )
		{
			Sandbox.UI.Notices.AddNotice( "warning", Color.Yellow, "The populator isn't ready on the host yet.", 4f );
			return;
		}

		Sandbox.UI.Notices.AddNotice( "forest", Color.White, $"Populating {plan.Spawns.Count} things", 3f );
	}

	/// <summary>
	/// A new random layout for the selected preset.
	/// </summary>
	public static void Reroll()
	{
		PopulatorStore.Current().Seed = Random.Shared.Next( 1, 999999 );
		PopulatorStore.Save();
		StartPlan();
	}

	public static void ClearPreview()
	{
		Populator.Local.Preview = null;
		Populator.Local.Grid = null;
		Populator.Local.PlanVersion++;
	}

	static Vector3 GetOrigin( Scene scene )
	{
		var player = Player.FindLocalPlayer();
		if ( player.IsValid() ) return player.WorldPosition;
		if ( scene.Camera != null ) return scene.Camera.WorldPosition;
		return Vector3.Zero;
	}

	/// <summary>
	/// The plan bucketed into square cells, with a heat colour per cell.
	/// </summary>
	public static List<PopulatorGridCell> GetGrid()
	{
		if ( Populator.Local.Grid != null ) return Populator.Local.Grid;

		var grid = new List<PopulatorGridCell>();
		Populator.Local.Grid = grid;
		Populator.Local.GridMax = 0;

		var plan = Populator.Local.Preview;
		if ( plan == null ) return grid;

		var size = GridSize();
		var counts = new Dictionary<long, int>();
		var lowest = new Dictionary<long, float>();

		foreach ( var s in plan.Spawns )
		{
			var cx = (int)MathF.Floor( s.Position.x / size );
			var cy = (int)MathF.Floor( s.Position.y / size );
			var key = ((long)cx << 32) | (uint)cy;

			counts[key] = (counts.ContainsKey( key ) ? counts[key] : 0) + 1;
			lowest[key] = lowest.ContainsKey( key ) ? MathF.Min( lowest[key], s.Position.z ) : s.Position.z;
		}

		var max = 0;
		foreach ( var c in counts.Values ) max = Math.Max( max, c );
		Populator.Local.GridMax = max;

		foreach ( var key in counts.Keys )
		{
			var count = counts[key];
			var cx = (int)(key >> 32);
			var cy = (int)(key & 0xFFFFFFFF);

			var t = max <= 1 ? 1f : (count - 1) / (float)(max - 1);
			var cell = new PopulatorGridCell();
			cell.Count = count;
			// Neutral white, so it never looks like a layer's colour: fainter for quiet cells, brighter for busy ones.
			cell.Color = new Color( 1f, 1f, 1f, 0.2f + 0.8f * t );
			cell.Center = new Vector3( (cx + 0.5f) * size, (cy + 0.5f) * size, lowest[key] + 4f );
			grid.Add( cell );
		}

		return grid;
	}
}

/// <summary>
/// Draws the local preview every frame, keeps it in step with the preset, and makes sure the host's
/// populator object exists.
/// </summary>
public sealed class PopulatorPreviewSystem : GameObjectSystem
{
	const float PinHeight = 96f;
	const float LabelDistance = 1100f;
	const int MaxLabels = 150;

	int _lastHash;
	bool _dirty;
	RealTimeSince _sinceChange;
	RealTimeSince _sinceCheck;

	public PopulatorPreviewSystem( Scene scene ) : base( scene )
	{
		Action frame = () => OnFrame();
		Listen( GameObjectSystem.Stage.FinishUpdate, 0, frame, "PopulatorPreview" );
	}

	/// <summary>
	/// A plan still being made for this scene would keep it alive: drop it.
	/// </summary>
	public override void Dispose()
	{
		var job = Populator.Local.Job;
		if ( job != null && job.Scene == Scene ) Populator.Local.Job = null;
		base.Dispose();
	}

	void OnFrame()
	{
		if ( !Game.IsPlaying || Scene != Game.ActiveScene ) return;

		if ( _sinceCheck > 0.25f )
		{
			_sinceCheck = 0;
			PopulatorNet.EnsureHost( Scene );
			WatchPreset();
		}

		PopulatorState.TickPlanning();
		DrawProgress();

		if ( !PopulatorState.ShowPreview() ) return;

		var plan = Populator.Local.Preview;
		if ( plan == null || plan.SceneId != Scene.Id ) return;

		Draw( plan );
	}

	/// <summary>
	/// While the host is spawning, a line at the top of the screen says how far along it is, menu open or not.
	/// </summary>
	void DrawProgress()
	{
		var status = Populator.Local.Status;
		if ( status == null || status.Batches == null ) return;

		var y = 96f;
		foreach ( var batch in status.Batches )
		{
			if ( !batch.Spawning || batch.Total <= 0 ) continue;

			var pct = Math.Clamp( batch.Processed * 100f / batch.Total, 0f, 100f );
			var text = $"Populating \"{batch.Label}\": {batch.Processed} / {batch.Total} ({pct.ToString( "0" )}%)";
			Scene.DebugOverlay.ScreenText( new Vector2( Screen.Width * 0.5f, y ), text, 18f, TextFlag.Center, Color.White, 0f );
			y += 26f;
		}
	}

	/// <summary>
	/// Saves edits, and replans the shown preview a moment after the preset stops changing.
	/// </summary>
	void WatchPreset()
	{
		var hash = PopulatorPlanner.HashConfig( PopulatorStore.Current() );
		if ( hash != _lastHash )
		{
			_lastHash = hash;
			_sinceChange = 0;
			_dirty = true;
		}

		if ( _dirty && _sinceChange > 0.4f )
		{
			_dirty = false;
			PopulatorStore.Save();
		}

		if ( PopulatorState.ShowPreview() && Populator.Local.Preview != null && _sinceChange > 0.4f && !PopulatorState.IsPlanning() && PopulatorState.IsStale() )
			PopulatorState.StartPlan();
	}

	void Draw( PopulatePlan plan )
	{
		var o = Scene.DebugOverlay;
		var xray = PopulatorState.XRay();
		var camPos = Scene.Camera != null ? Scene.Camera.WorldPosition : Vector3.Zero;

		// The preset's area in white, and any layer with its own area in that layer's colour.
		if ( plan.Circular ) DrawCircle( o, plan.Center, plan.Radius, Color.White.WithAlpha( 0.5f ), xray );
		else o.Box( plan.Area, Color.White.WithAlpha( 0.15f ), 0f, global::Transform.Zero, false );

		foreach ( var layer in plan.Layers )
		{
			if ( !layer.OwnArea ) continue;
			if ( layer.Circular ) DrawCircle( o, layer.Center, layer.Radius, layer.Color.WithAlpha( 0.8f ), xray );
			else o.Box( layer.Area, layer.Color.WithAlpha( 0.25f ), 0f, global::Transform.Zero, false );
		}

		// A pin per spawn: a vertical line, a cross on the floor, and a name when close.
		var labels = 0;
		var labelDist2 = LabelDistance * LabelDistance;

		foreach ( var s in plan.Spawns )
		{
			var color = plan.Layers[s.Layer].Color;
			var p = s.Position;

			o.Line( p, p + Vector3.Up * PinHeight, color, 0f, global::Transform.Zero, xray );
			o.Line( p + new Vector3( -10, 0, 1 ), p + new Vector3( 10, 0, 1 ), color, 0f, global::Transform.Zero, xray );
			o.Line( p + new Vector3( 0, -10, 1 ), p + new Vector3( 0, 10, 1 ), color, 0f, global::Transform.Zero, xray );

			if ( labels < MaxLabels && (p - camPos).LengthSquared < labelDist2 )
			{
				labels++;
				o.Text( p + Vector3.Up * (PinHeight + 10f), s.Title ?? s.Ident, 14f, TextFlag.Center, color, 0f, xray );
			}
		}

		if ( PopulatorState.ShowDensityGrid() )
			DrawGrid( o, camPos, xray );
	}

	static void DrawCircle( DebugOverlaySystem o, Vector3 c, float radius, Color color, bool xray )
	{
		var z = c.z + 8f;
		for ( int i = 0; i < 64; i++ )
		{
			var a0 = i / 64f * MathF.PI * 2f;
			var a1 = (i + 1) / 64f * MathF.PI * 2f;
			var p0 = new Vector3( c.x + MathF.Cos( a0 ) * radius, c.y + MathF.Sin( a0 ) * radius, z );
			var p1 = new Vector3( c.x + MathF.Cos( a1 ) * radius, c.y + MathF.Sin( a1 ) * radius, z );
			o.Line( p0, p1, color, 0f, global::Transform.Zero, xray );
		}
	}

	void DrawGrid( DebugOverlaySystem o, Vector3 camPos, bool xray )
	{
		var size = PopulatorState.GridSize();
		var half = size * 0.5f - 8f;
		var reach = MathF.Max( LabelDistance, size * 3f );
		var labelDist2 = reach * reach;

		foreach ( var cell in PopulatorState.GetGrid() )
		{
			var p = cell.Center;
			var a = p + new Vector3( -half, -half, 0 );
			var b = p + new Vector3( half, -half, 0 );
			var c = p + new Vector3( half, half, 0 );
			var d = p + new Vector3( -half, half, 0 );

			o.Line( a, b, cell.Color, 0f, global::Transform.Zero, xray );
			o.Line( b, c, cell.Color, 0f, global::Transform.Zero, xray );
			o.Line( c, d, cell.Color, 0f, global::Transform.Zero, xray );
			o.Line( d, a, cell.Color, 0f, global::Transform.Zero, xray );

			// Hatching: more lines for busier cells, so density reads at a glance.
			var lines = Math.Clamp( cell.Count, 1, 12 );
			var hatch = cell.Color.WithAlpha( cell.Color.a * 0.5f );
			for ( int i = 1; i < lines; i++ )
			{
				var t = i / (float)lines * 2f - 1f;
				o.Line( p + new Vector3( -half, t * half, 0 ), p + new Vector3( half, t * half, 0 ), hatch, 0f, global::Transform.Zero, xray );
			}

			if ( (p - camPos).LengthSquared < labelDist2 )
				o.Text( p + Vector3.Up * 24f, cell.Count.ToString(), 20f, TextFlag.Center, cell.Color, 0f, xray );
		}
	}
}
