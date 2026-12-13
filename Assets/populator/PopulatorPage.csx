//
// The Populator page in the spawn menu's Utilities tab (World group). Admins pick a preset, edit its
// layers and their pools, preview where everything lands, populate, and clean up again.
//

using Sandbox.UI;

[Icon( "forest" ), Title( "Populator" ), Group( "#spawnmenu.utility.group.world" ), Order( 5 )]
public sealed class PopulatorPage : UtilityPage
{
	const string Css =
		".populator { flex-direction: column; gap: 6px; padding-bottom: 32px; }" +
		".populator .row { flex-direction: row; align-items: center; gap: 4px; flex-shrink: 0; }" +
		".populator .wrap { flex-wrap: wrap; }" +
		".populator .grow { flex-grow: 1; flex-shrink: 1; min-width: 0px; }" +
		".populator .muted { opacity: 0.55; font-size: 12px; }" +
		".populator .note { font-size: 12px; opacity: 0.75; }" +
		".populator .problem { font-size: 12px; color: #ffcc55; }" +
		".populator .heading { font-size: 13px; font-weight: 600; opacity: 0.85; margin-top: 10px; text-transform: uppercase; letter-spacing: 1px; flex-shrink: 0; }" +
		".populator .list { flex-direction: column; gap: 2px; flex-shrink: 0; }" +
		".populator .scroll { flex-direction: column; gap: 2px; max-height: 260px; overflow: scroll; flex-shrink: 0; }" +
		".populator .item { flex-direction: row; align-items: center; gap: 6px; padding: 3px 6px; border-radius: 4px; background-color: rgba( 255, 255, 255, 0.04 ); flex-shrink: 0; }" +
		".populator .item:hover { background-color: rgba( 255, 255, 255, 0.09 ); }" +
		".populator .item.selected { background-color: rgba( 80, 160, 255, 0.28 ); }" +
		".populator .item.off { opacity: 0.5; }" +
		".populator .clickable { cursor: pointer; }" +
		".populator .swatch { width: 12px; height: 12px; border-radius: 6px; flex-shrink: 0; }" +
		".populator .textentry.weight { width: 64px; flex-shrink: 0; flex-grow: 0; }" +
		".populator .pct { width: 44px; font-size: 12px; opacity: 0.7; text-align: right; flex-shrink: 0; }" +
		".populator .search { flex-grow: 1; }" +
		".populator .primary { background-color: rgba( 60, 170, 90, 0.55 ); }" +
		".populator .danger { background-color: rgba( 200, 70, 60, 0.35 ); }" +
		".populator .chip { flex-shrink: 0; }" +
		".populator .bar { height: 6px; border-radius: 3px; background-color: rgba( 255, 255, 255, 0.12 ); flex-shrink: 0; margin-bottom: 4px; }" +
		".populator .bar .fill { height: 100%; border-radius: 3px; background-color: rgb( 78, 161, 255 ); }" +
		".populator .menu-control.chip.picked { background-color: rgba( 78, 161, 255, 0.55 ); border: 1px solid rgba( 140, 200, 255, 0.9 ); color: white; }";

	Panel _presetRow;
	UISheet _presetSheet;
	Panel _layerList;
	UISheet _layerSheet;
	Label _poolHeading;
	Panel _poolList;
	Panel _catalogControls;
	Panel _catalogList;
	Panel _planInfo;
	Label _statusLabel;
	Panel _progressBox;

	List<PopulatorPoolEntry> _percentEntries = new List<PopulatorPoolEntry>();
	List<Label> _percentLabels = new List<Label>();

	string _source;
	string _filter;
	string _search = "";
	List<string> _mountTags = new List<string>();
	List<PopulatorCatalogItem> _results = new List<PopulatorCatalogItem>();
	bool _loading;
	Task _mountLoad;
	int _catalogVersion;

	string _layerSignature = "";
	int _seenPlan = -1;
	int _seenStatus = -1;
	RealTimeSince _sinceRefresh;
	bool _built;

	public override bool IsPageVisible()
	{
		return Permissions.Has( Connection.Local, Permissions.Admin );
	}

	/// <summary>
	/// Kept empty on purpose: the utility tab makes a throwaway instance of every page just to ask
	/// <see cref="IsPageVisible"/>, so the real building waits for the first tick on screen.
	/// </summary>
	public PopulatorPage()
	{
		AddClass( "page" );
		AddClass( "populator" );
	}

	void BuildOnce()
	{
		_built = true;
		_source = PopulatorCatalog.SourceNpcs;
		_filter = PopulatorCatalog.AnyPrefab;
		StyleSheet.Parse( Css, true );

		BuildAll();

		if ( PopulatorState.ShowPreview() && (Populator.Local.Preview == null || PopulatorState.IsStale()) )
			PopulatorState.StartPlan();
	}

	// ---------------------------------------------------------------- helpers

	static Label AddLabel( Panel parent, string text, string cls )
	{
		var label = new Label();
		label.Text = text;
		if ( cls != null ) label.AddClass( cls );
		parent.AddChild( label );
		return label;
	}

	static Panel AddPanel( Panel parent, string cls )
	{
		var panel = new Panel();
		if ( cls != null ) panel.AddClass( cls );
		parent.AddChild( panel );
		return panel;
	}

	static UIButton AddButton( Panel parent, string icon, string text, Action onClick )
	{
		var button = new UIButton();
		button.Icon = icon;
		button.Text = text;
		button.AddEventListener( "onclick", onClick );
		parent.AddChild( button );
		return button;
	}

	static UIButton AddIconButton( Panel parent, string icon, string tooltip, Action onClick )
	{
		var button = AddButton( parent, icon, tooltip, onClick );
		button.MakeIconOnly();
		return button;
	}

	static SwitchControl AddSwitch( Panel parent, string text, bool value, Action<bool> changed )
	{
		var row = AddPanel( parent, "row" );
		var toggle = new SwitchControl();
		toggle.Value = value;
		toggle.OnValueChanged = changed;
		row.AddChild( toggle );
		AddLabel( row, text, "grow" );
		return toggle;
	}

	static UIButton AddChip( Panel parent, string text, bool active, Action onClick )
	{
		var chip = AddButton( parent, null, text, onClick );
		chip.AddClass( "chip" );
		if ( active ) chip.AddClass( "picked" );
		return chip;
	}

	static Panel AddSwatch( Panel parent, Color color )
	{
		var swatch = AddPanel( parent, "swatch" );
		swatch.Style.BackgroundColor = color;
		return swatch;
	}

	static Color HueColor( float hue )
	{
		var h = (hue % 360f) / 60f;
		var x = 1f - MathF.Abs( h % 2f - 1f );
		var low = 0.25f;
		var mid = low + 0.75f * x;
		if ( h < 1f ) return new Color( 1f, mid, low );
		if ( h < 2f ) return new Color( mid, 1f, low );
		if ( h < 3f ) return new Color( low, 1f, mid );
		if ( h < 4f ) return new Color( low, mid, 1f );
		if ( h < 5f ) return new Color( mid, low, 1f );
		return new Color( 1f, low, mid );
	}

	// ---------------------------------------------------------------- layout

	void BuildAll()
	{
		DeleteChildren( true );

		AddLabel( this, "Fill the map with a mix of props, entities and NPCs. Each layer has its own amount and placement; its pool decides what spawns, by weight.", "note" );

		// Presets
		AddLabel( this, "Preset", "heading" );
		_presetRow = AddPanel( this, "list" );
		BuildPresetRow();

		_presetSheet = new UISheet();
		_presetSheet.PropertyFilter = p => UISheet.PropertiesAndButtons( p );
		_presetSheet.Target = PopulatorStore.Current();
		AddChild( _presetSheet );

		// Layers
		AddLabel( this, "Layers", "heading" );
		_layerList = AddPanel( this, "list" );
		var layerButtons = AddPanel( this, "row" );
		Action cb1 = () => AddLayer();
		AddButton( layerButtons, "add", "Add layer", cb1 );
		BuildLayers();

		_layerSheet = new UISheet();
		_layerSheet.PropertyFilter = p => UISheet.PropertiesAndButtons( p );
		_layerSheet.Target = PopulatorStore.CurrentLayer();
		AddChild( _layerSheet );

		// Pool
		_poolHeading = AddLabel( this, "Pool", "heading" );
		_poolList = AddPanel( this, "list" );
		BuildPool();

		// Catalog
		AddLabel( this, "Add to pool", "heading" );
		_catalogControls = AddPanel( this, "list" );
		_catalogList = AddPanel( this, "scroll" );
		BuildCatalogControls();
		RefreshCatalog();

		// Preview
		AddLabel( this, "Preview", "heading" );
		Action<bool> cb2 = v => SetPreview( v );
		AddSwitch( this, "Show where things will spawn", PopulatorState.ShowPreview(), cb2 );
		Action<bool> cb3 = v => PopulatorState.SetShowDensityGrid( v );
		AddSwitch( this, "Density grid", PopulatorState.ShowDensityGrid(), cb3 );
		Action<bool> cb4 = v => PopulatorState.SetXRay( v );
		AddSwitch( this, "See pins through walls", PopulatorState.XRay(), cb4 );
		AddLabel( this, "Each pin is one spawn, in its layer's colour (the dots next to the layers). The density grid is white: the brighter and more hatched a square, the more spawns land in it, and the number is how many.", "muted" );

		var gridRow = AddPanel( this, "row" );
		AddLabel( gridRow, "Grid cell size", "grow" );
		var gridSize = new TextEntry();
		gridSize.Numeric = true;
		gridSize.AddClass( "weight" );
		gridSize.AddClass( "menu-input" );
		gridSize.Text = ((int)PopulatorState.GridSize()).ToString();
		gridSize.OnTextEdited = s => SetGridSize( s );
		gridRow.AddChild( gridSize );

		var planButtons = AddPanel( this, "row wrap" );
		Action cb5 = () => PopulatorState.StartPlan();
		AddButton( planButtons, "refresh", "Preview", cb5 );
		Action cb6 = () => PopulatorState.Reroll();
		AddButton( planButtons, "casino", "Reroll", cb6 );
		Action cb7 = () => PopulatorState.StartPopulate();
		AddButton( planButtons, "forest", "Populate", cb7 ).AddClass( "primary" );

		_progressBox = AddPanel( this, "list" );
		_planInfo = AddPanel( this, "list" );
		BuildPlanInfo();

		// Cleanup
		AddLabel( this, "Clean up", "heading" );
		var clean = AddPanel( this, "row wrap" );
		Action cb8 = () => PopulatorNet.RequestUndoLast();
		AddButton( clean, "undo", "Undo last populate", cb8 );
		Action cb9 = () => ClearLayer();
		AddButton( clean, "layers_clear", "Clear this layer", cb9 );
		Action cb10 = () => PopulatorNet.RequestClearAll();
		AddButton( clean, "delete_sweep", "Clear everything", cb10 ).AddClass( "danger" );
		_statusLabel = AddLabel( this, "", "note" );
		UpdateStatus();

	}

	// ---------------------------------------------------------------- presets

	void BuildPresetRow()
	{
		_presetRow.DeleteChildren( true );

		var lib = PopulatorStore.Library();
		PopulatorStore.Current();

		var chips = AddPanel( _presetRow, "row wrap" );
		for ( int i = 0; i < lib.Presets.Count; i++ )
		{
			var index = i;
			Action pick = () => SelectPreset( index.ToString() );
			AddChip( chips, lib.Presets[i].Name, i == lib.Selected, pick );
		}

		var actions = AddPanel( _presetRow, "row" );
		Action cb11 = () => NewPreset( false );
		AddButton( actions, "add", "New", cb11 );
		Action cb12 = () => NewPreset( true );
		AddButton( actions, "content_copy", "Duplicate", cb12 );
		Action cb13 = () => AddStarter();
		AddIconButton( actions, "auto_awesome", "Add the Carmageddon 2 starter preset", cb13 );
		Action cb14 = () => DeletePreset();
		AddIconButton( actions, "delete", "Delete this preset", cb14 );
	}

	void SelectPreset( string value )
	{
		int index;
		if ( !int.TryParse( value, out index ) ) return;

		var lib = PopulatorStore.Library();
		if ( index == lib.Selected ) return;

		lib.Selected = index;
		Populator.Local.SelectedLayer = 0;
		PopulatorStore.Save();
		OnPresetChanged();
	}

	void NewPreset( bool duplicate )
	{
		var lib = PopulatorStore.Library();
		var preset = duplicate ? PopulatorStore.Clone( PopulatorStore.Current() ) : PopulatorStore.CreateEmpty();
		if ( duplicate ) preset.Name = preset.Name + " (copy)";

		lib.Presets.Add( preset );
		lib.Selected = lib.Presets.Count - 1;
		Populator.Local.SelectedLayer = 0;
		PopulatorStore.Save();
		OnPresetChanged();
	}

	void AddStarter()
	{
		var lib = PopulatorStore.Library();
		lib.Presets.Add( PopulatorStore.CreateCarmageddon() );
		lib.Selected = lib.Presets.Count - 1;
		Populator.Local.SelectedLayer = 0;
		PopulatorStore.Save();
		OnPresetChanged();
	}

	void DeletePreset()
	{
		var lib = PopulatorStore.Library();
		if ( lib.Presets.Count <= 1 )
		{
			Notices.AddNotice( "info", Color.White, "Keep at least one preset.", 3f );
			return;
		}

		lib.Presets.RemoveAt( lib.Selected );
		lib.Selected = Math.Max( 0, lib.Selected - 1 );
		Populator.Local.SelectedLayer = 0;
		PopulatorStore.Save();
		OnPresetChanged();
	}

	void OnPresetChanged()
	{
		BuildPresetRow();
		_presetSheet.Target = PopulatorStore.Current();
		OnLayerChanged();
		if ( PopulatorState.ShowPreview() ) PopulatorState.StartPlan();
	}

	// ---------------------------------------------------------------- layers

	string LayerSignature()
	{
		var preset = PopulatorStore.Current();
		var sb = new System.Text.StringBuilder();
		sb.Append( Populator.Local.SelectedLayer ).Append( '|' );
		foreach ( var layer in preset.Layers )
		{
			sb.Append( layer.Name ).Append( layer.Enabled ).Append( layer.Color.Hex ).Append( layer.Mode )
				.Append( layer.Count ).Append( layer.Density ).Append( layer.Pool.Count ).Append( '|' );
		}
		return sb.ToString();
	}

	void BuildLayers()
	{
		_layerList.DeleteChildren( true );
		_layerSignature = LayerSignature();

		var preset = PopulatorStore.Current();
		var plan = Populator.Local.Preview;
		var status = Populator.Local.Status;

		for ( int i = 0; i < preset.Layers.Count; i++ )
		{
			var index = i;
			var layer = preset.Layers[i];

			var row = AddPanel( _layerList, "item" );
			row.AddClass( "clickable" );
			if ( i == Populator.Local.SelectedLayer ) row.AddClass( "selected" );
			if ( !layer.Enabled ) row.AddClass( "off" );
			Action cb15 = () => SelectLayer( index );
			row.AddEventListener( "onclick", cb15 );

			AddSwatch( row, layer.Color );
			AddLabel( row, layer.Name, "grow" );

			var amount = layer.Mode == PopulateAmountMode.Count ? layer.Count.ToString() : layer.Density.ToString( "0.##" ) + "/1000²";
			var summary = $"{amount} · {layer.Pool.Count} in pool";

			if ( plan != null && PopulatorState.IsForActiveScene( plan ) && i < plan.Layers.Count && plan.Layers[i].Name == layer.Name )
				summary += $" · {plan.Layers[i].Placed} planned";

			if ( status != null && status.Layers != null && status.Layers.ContainsKey( layer.Name ) )
				summary += $" · {status.Layers[layer.Name]} spawned";

			AddLabel( row, summary, "muted" );

			Action cb16 = () => MoveLayer( index );
			AddIconButton( row, "arrow_upward", "Move up (earlier layers get first pick)", cb16 );
			Action cb17 = () => RemoveLayer( index );
			AddIconButton( row, "close", "Remove layer", cb17 );
		}

		if ( preset.Layers.Count == 0 )
			AddLabel( _layerList, "No layers yet.", "muted" );
	}

	void SelectLayer( int index )
	{
		if ( Populator.Local.SelectedLayer == index ) return;
		Populator.Local.SelectedLayer = index;
		OnLayerChanged();
	}

	void AddLayer()
	{
		var preset = PopulatorStore.Current();
		var hue = (preset.Layers.Count * 67) % 360;
		var layer = PopulatorStore.CreateLayer( $"Layer {preset.Layers.Count + 1}", HueColor( hue ) );
		preset.Layers.Add( layer );
		Populator.Local.SelectedLayer = preset.Layers.Count - 1;
		OnLayerChanged();
	}

	void RemoveLayer( int index )
	{
		var preset = PopulatorStore.Current();
		if ( index < 0 || index >= preset.Layers.Count ) return;
		preset.Layers.RemoveAt( index );
		Populator.Local.SelectedLayer = Math.Max( 0, Math.Min( Populator.Local.SelectedLayer, preset.Layers.Count - 1 ) );
		OnLayerChanged();
	}

	void MoveLayer( int index )
	{
		var preset = PopulatorStore.Current();
		if ( index <= 0 || index >= preset.Layers.Count ) return;
		var layer = preset.Layers[index];
		preset.Layers.RemoveAt( index );
		preset.Layers.Insert( index - 1, layer );
		Populator.Local.SelectedLayer = index - 1;
		OnLayerChanged();
	}

	void ClearLayer()
	{
		var layer = PopulatorStore.CurrentLayer();
		if ( layer != null ) PopulatorNet.RequestClearLayer( layer.Name );
	}

	void OnLayerChanged()
	{
		BuildLayers();
		_layerSheet.Target = PopulatorStore.CurrentLayer();
		BuildPool();
	}

	// ---------------------------------------------------------------- pool

	void BuildPool()
	{
		_poolList.DeleteChildren( true );
		_percentEntries.Clear();
		_percentLabels.Clear();

		var layer = PopulatorStore.CurrentLayer();
		if ( layer == null )
		{
			_poolHeading.Text = "Pool";
			AddLabel( _poolList, "Add a layer first.", "muted" );
			return;
		}

		_poolHeading.Text = "Pool · " + layer.Name;

		if ( layer.Pool.Count == 0 )
		{
			AddLabel( _poolList, "Empty. Add NPCs, entities, mounted game content or props below.", "muted" );
			return;
		}

		var header = AddPanel( _poolList, "row" );
		AddLabel( header, "What", "muted grow" );
		AddLabel( header, "Weight", "muted" );

		foreach ( var e in layer.Pool )
		{
			var entry = e;
			var row = AddPanel( _poolList, "item" );

			var text = AddPanel( row, "list grow" );
			AddLabel( text, entry.Title ?? entry.Ident, null );
			AddLabel( text, PopulatorCatalog.Kind( entry.Ident ) + (PopulatorStore.IsGroup( entry ) ? " (picks one member at random)" : ""), "muted" );

			var weight = new TextEntry();
			weight.Numeric = true;
			weight.AddClass( "weight" );
			weight.AddClass( "menu-input" );
			weight.Text = entry.Weight.ToString( "0.##" );
			weight.OnTextEdited = s => SetWeight( entry, s );
			row.AddChild( weight );

			var pct = AddLabel( row, "", "pct" );
			_percentEntries.Add( entry );
			_percentLabels.Add( pct );

			Action cb18 = () => RemoveEntry( entry );
			AddIconButton( row, "close", "Remove from pool", cb18 );
		}

		UpdatePercents();
	}

	void SetWeight( PopulatorPoolEntry entry, string text )
	{
		float value;
		if ( !float.TryParse( text, out value ) ) return;
		entry.Weight = Math.Max( 0f, value );
		UpdatePercents();
	}

	void UpdatePercents()
	{
		var layer = PopulatorStore.CurrentLayer();
		if ( layer == null ) return;

		var total = PopulatorStore.TotalWeight( layer );
		for ( int i = 0; i < _percentEntries.Count; i++ )
		{
			var w = Math.Max( 0f, _percentEntries[i].Weight );
			_percentLabels[i].Text = total > 0 ? (w / total * 100f).ToString( "0" ) + "%" : "0%";
		}
	}

	void RemoveEntry( PopulatorPoolEntry entry )
	{
		var layer = PopulatorStore.CurrentLayer();
		if ( layer == null ) return;
		layer.Pool.Remove( entry );
		BuildPool();
		BuildLayers();
	}

	void AddToPool( string ident, string title )
	{
		var layer = PopulatorStore.CurrentLayer();
		if ( layer == null || string.IsNullOrEmpty( ident ) ) return;

		foreach ( var existing in layer.Pool )
		{
			if ( existing.Ident == ident )
			{
				Notices.AddNotice( "info", Color.White, $"{title} is already in the pool.", 2f );
				return;
			}
		}

		layer.Pool.Add( PopulatorStore.CreateEntry( ident, title, 1f ) );
		BuildPool();
		BuildLayers();
	}

	// ---------------------------------------------------------------- catalog

	bool IsMountSource()
	{
		return _source.StartsWith( PopulatorCatalog.MountPrefix );
	}

	string MountIdent()
	{
		return _source.Substring( PopulatorCatalog.MountPrefix.Length );
	}

	void BuildCatalogControls()
	{
		_catalogControls.DeleteChildren( true );

		var sources = AddPanel( _catalogControls, "row wrap" );
		foreach ( var s in PopulatorCatalog.GetSources() )
		{
			var key = s.Key;
			Action pickSource = () => SetSource( key );
			AddChip( sources, s.Title, key == _source, pickSource );
		}

		if ( IsMountSource() )
		{
			var filters = AddPanel( _catalogControls, "row wrap" );
			AddLabel( filters, "Show:", "muted" );
			Action all = () => SetFilter( PopulatorCatalog.AnyPrefab );
			AddChip( filters, "All prefabs", _filter == PopulatorCatalog.AnyPrefab, all );
			foreach ( var t in _mountTags )
			{
				var tag = t;
				Action pickTag = () => SetFilter( tag );
				AddChip( filters, tag, _filter == tag, pickTag );
			}
			Action models = () => SetFilter( PopulatorCatalog.Models );
			AddChip( filters, "Models", _filter == PopulatorCatalog.Models, models );
		}

		if ( _source == PopulatorCatalog.SourceProp )
		{
			AddLabel( _catalogControls, "Type a cloud package (facepunch.oildrum), a model path (models/foo.vmdl) or a mount:// path.", "muted" );

			var propRow = AddPanel( _catalogControls, "row" );
			var entry = new TextEntry();
			entry.AddClass( "search" );
			entry.AddClass( "menu-input" );
			entry.Placeholder = "facepunch.oildrum";
			propRow.AddChild( entry );
			Action cb19 = () => AddTyped( entry.Text );
			AddButton( propRow, "add", "Add", cb19 );

			Action cb20 = () => AddLookedAt();
			AddButton( _catalogControls, "visibility", "Add the prop I'm looking at", cb20 );
			return;
		}

		var search = new TextEntry();
		search.AddClass( "search" );
		search.AddClass( "menu-input" );
		search.Placeholder = "Search…";
		search.Text = _search;
		search.OnTextEdited = s => SetSearch( s );
		_catalogControls.AddChild( search );
	}

	void SetSource( string value )
	{
		if ( value == null || value == _source ) return;
		_source = value;
		_filter = PopulatorCatalog.AnyPrefab;
		_mountTags = new List<string>();
		BuildCatalogControls();
		RefreshCatalog();
	}

	void SetFilter( string value )
	{
		if ( value == null || value == _filter ) return;
		_filter = value;
		BuildCatalogControls();
		RefreshCatalog();
	}

	void SetSearch( string value )
	{
		_search = value ?? "";
		RefreshCatalog();
	}

	void RefreshCatalog()
	{
		_catalogVersion++;
		var version = _catalogVersion;

		if ( _source == PopulatorCatalog.SourceProp )
		{
			_results = new List<PopulatorCatalogItem>();
			BuildCatalogList();
			return;
		}

		if ( _source == PopulatorCatalog.SourceNpcs || _source == PopulatorCatalog.SourceEntities )
		{
			_results = PopulatorCatalog.GetEntities( _source == PopulatorCatalog.SourceNpcs, _search );
			BuildCatalogList();
			return;
		}

		_loading = true;
		BuildCatalogList();
		_mountLoad = LoadMount( version );
	}

	async Task LoadMount( int version )
	{
		var ident = MountIdent();
		var needTags = _mountTags.Count == 0;

		Task<List<PopulatorCatalogItem>> load = PopulatorCatalog.GetMountItemsAsync( ident, _filter, _search );
		var items = await load;
		if ( version != _catalogVersion ) return;

		if ( needTags )
		{
			Task<List<string>> loadTags = PopulatorCatalog.GetMountTagsAsync( ident );
			var tags = await loadTags;
			_mountTags = tags;
			if ( version != _catalogVersion ) return;
			BuildCatalogControls();
		}

		_results = items;
		_loading = false;
		BuildCatalogList();
	}

	void BuildCatalogList()
	{
		_catalogList.DeleteChildren( true );

		if ( _source == PopulatorCatalog.SourceProp ) return;

		if ( _loading )
		{
			AddLabel( _catalogList, "Loading (mounting the game the first time can take a moment)…", "muted" );
			return;
		}

		var entitySource = _source == PopulatorCatalog.SourceNpcs || _source == PopulatorCatalog.SourceEntities;
		if ( entitySource && !Populator.Local.EntityScanEverywhere )
		{
			Action scanAll = () => ScanEverywhere();
			var scan = AddButton( _catalogList, "travel_explore", "Missing something? Search every folder (takes a moment)", scanAll );
			scan.AddClass( "chip" );
		}

		if ( _results.Count == 0 )
		{
			AddLabel( _catalogList, IsMountSource() ? "Nothing here. Is the game installed?" : "Nothing matches.", "muted" );
			return;
		}

		var bulk = AddPanel( _catalogList, "row wrap" );
		var groupIdent = GroupIdent();
		if ( groupIdent != null )
		{
			Action cb21 = () => AddGroup();
			AddButton( bulk, "category", $"Add all {_results.Count} as one entry", cb21 );
		}
		Action cb22 = () => AddAllSeparately();
		AddButton( bulk, "playlist_add", $"Add all {_results.Count} separately", cb22 );

		var shown = 0;
		foreach ( var r in _results )
		{
			if ( shown >= 150 )
			{
				AddLabel( _catalogList, $"…and {_results.Count - shown} more. Search to narrow it down.", "muted" );
				break;
			}

			shown++;
			var item = r;
			var row = AddPanel( _catalogList, "item" );
			row.AddClass( "clickable" );
			Action cb23 = () => AddToPool( item.Ident, item.Title );
			row.AddEventListener( "onclick", cb23 );

			var text = AddPanel( row, "list grow" );
			AddLabel( text, item.Title, null );
			AddLabel( text, item.Kind, "muted" );
			Action cb24 = () => AddToPool( item.Ident, item.Title );
			AddIconButton( row, "add", "Add to pool", cb24 );
		}
	}

	/// <summary>
	/// The group ident for what's listed, so a whole category can be one pool entry.
	/// </summary>
	string GroupIdent()
	{
		if ( _source == PopulatorCatalog.SourceNpcs ) return PopulatorCatalog.EntityGroupIdent( true, _search );
		if ( _source == PopulatorCatalog.SourceEntities ) return PopulatorCatalog.EntityGroupIdent( false, _search );
		if ( IsMountSource() ) return PopulatorCatalog.MountGroupIdent( MountIdent(), _filter, _search );
		return null;
	}

	string GroupTitle()
	{
		var what = _source == PopulatorCatalog.SourceNpcs ? "NPCs" : _source == PopulatorCatalog.SourceEntities ? "entities" : "";
		if ( IsMountSource() )
		{
			var title = MountIdent();
			foreach ( var s in PopulatorCatalog.GetSources() )
				if ( s.Key == _source ) title = s.Title;

			what = title + (_filter == PopulatorCatalog.AnyPrefab ? " prefabs" : _filter == PopulatorCatalog.Models ? " models" : " " + _filter);
		}

		var title2 = "All " + what;
		if ( !string.IsNullOrWhiteSpace( _search ) ) title2 += $" matching \"{_search}\"";
		return title2;
	}

	void AddGroup()
	{
		var ident = GroupIdent();
		if ( ident == null ) return;
		Populator.Local.GroupCache.Remove( ident );
		AddToPool( ident, GroupTitle() );
	}

	void AddAllSeparately()
	{
		var layer = PopulatorStore.CurrentLayer();
		if ( layer == null ) return;

		var added = 0;
		foreach ( var item in _results )
		{
			if ( added >= 500 ) break;

			var exists = false;
			foreach ( var e in layer.Pool )
				if ( e.Ident == item.Ident ) exists = true;
			if ( exists ) continue;

			layer.Pool.Add( PopulatorStore.CreateEntry( item.Ident, item.Title, 1f ) );
			added++;
		}

		BuildPool();
		BuildLayers();
	}

	void ScanEverywhere()
	{
		PopulatorCatalog.RescanEntities( true );
		RefreshCatalog();
	}

	void AddTyped( string text )
	{
		var ident = PopulatorCatalog.IdentFromText( text );
		if ( ident == null ) return;
		AddToPool( ident, text.Trim() );
	}

	void AddLookedAt()
	{
		var item = PopulatorCatalog.FromLookedAtProp();
		if ( item == null )
		{
			Notices.AddNotice( "info", Color.White, "Look at a prop first (close the menu, aim, reopen).", 3f );
			return;
		}

		AddToPool( item.Ident, item.Title );
	}

	// ---------------------------------------------------------------- preview & status

	void SetPreview( bool value )
	{
		PopulatorState.SetShowPreview( value );
		if ( value ) PopulatorState.StartPlan();
	}

	void SetGridSize( string text )
	{
		float value;
		if ( float.TryParse( text, out value ) && value >= 128f ) PopulatorState.SetGridSize( value );
	}

	void BuildPlanInfo()
	{
		_planInfo.DeleteChildren( true );
		_seenPlan = Populator.Local.PlanVersion;

		var plan = Populator.Local.Preview;
		if ( PopulatorState.IsPlanning() )
		{
			var job = Populator.Local.Job;
			AddLabel( _planInfo, job != null && job.Status != null ? job.Status : "Planning…", "muted" );
			return;
		}

		if ( plan == null || !PopulatorState.IsForActiveScene( plan ) )
		{
			AddLabel( _planInfo, "No plan yet. Press Preview to see where things will go.", "muted" );
			return;
		}

		var total = AddLabel( _planInfo, $"{plan.Spawns.Count} planned for \"{plan.PresetName}\"" + (plan.BuiltNavMesh ? " (built a navmesh for this map)" : plan.UsedNavMesh ? " (using the navmesh)" : ""), "note" );
		if ( PopulatorState.IsStale() ) total.Text += " · out of date, press Preview";

		if ( plan.Spawns.Count > 800 )
			AddLabel( _planInfo, $"That's a lot of things at once. Everything spawned keeps running, so it costs frame rate for as long as it's alive: about 2,200 Carmageddon 2 power-ups and peds ran at roughly 1 fps in testing. A Max count on the layers keeps it in check.", "problem" );

		foreach ( var layer in plan.Layers )
		{
			var row = AddPanel( _planInfo, "row" );
			AddSwatch( row, layer.Color );
			var text = layer.Target > 0 ? $"{layer.Name}: {layer.Placed} of {layer.Target}" : $"{layer.Name}: {layer.Placed}";
			AddLabel( row, text, "grow" );

			if ( layer.Problem != null )
				AddLabel( _planInfo, layer.Problem, "problem" );
		}
	}

	void UpdateStatus()
	{
		_seenStatus = Populator.Local.StatusVersion;
		var status = Populator.Local.Status;

		// Live progress for every populate still spawning, right under the Populate button.
		_progressBox.DeleteChildren( true );
		if ( status != null )
		{
			foreach ( var batch in status.Batches )
			{
				if ( !batch.Spawning || batch.Total <= 0 ) continue;

				var pct = Math.Clamp( batch.Processed * 100f / batch.Total, 0f, 100f );
				var row = AddPanel( _progressBox, "row" );
				AddLabel( row, $"Spawning \"{batch.Label}\"", "grow" );
				AddLabel( row, $"{batch.Processed} / {batch.Total} ({pct.ToString( "0" )}%)", "muted" );

				var bar = AddPanel( _progressBox, "bar" );
				var fill = AddPanel( bar, "fill" );
				fill.Style.Width = Length.Percent( pct );
			}
		}

		if ( status == null || (status.Total == 0 && status.Queued == 0) )
		{
			_statusLabel.Text = "Nothing populated right now.";
			return;
		}

		var text = $"{status.Total} populated object(s) in {status.Batches.Count} batch(es)";
		if ( status.Queued > 0 ) text += $" · {status.Queued} still to spawn";
		_statusLabel.Text = text;
	}

	/// <summary>
	/// Shows only the settings that apply: Count for a fixed count, Density and Max count for density, Radius
	/// for "Around me". Scripts can't use [ShowIf], so this hides the sheet's rows the way [ShowIf] would.
	/// </summary>
	void ApplyRowVisibility()
	{
		var layer = PopulatorStore.CurrentLayer();
		if ( layer != null && _layerSheet != null )
		{
			var fixedCount = layer.Mode == PopulateAmountMode.Count;
			SetRowHidden( _layerSheet, "Count", !fixedCount );
			SetRowHidden( _layerSheet, "Density", fixedCount );
			SetRowHidden( _layerSheet, "Max count", fixedCount );
			SetRowHidden( _layerSheet, "Radius", layer.Area != PopulateLayerArea.AroundMe );
		}

		if ( _presetSheet != null )
			SetRowHidden( _presetSheet, "Radius", PopulatorStore.Current().Area != PopulateArea.AroundMe );
	}

	/// <summary>
	/// Hides the sheet row whose label is <paramref name="title"/>. The rows are rebuilt when the sheet's
	/// target changes, so this looks them up each time rather than keeping them.
	/// </summary>
	static void SetRowHidden( Panel sheet, string title, bool hidden )
	{
		var stack = new Stack<Panel>();
		stack.Push( sheet );

		while ( stack.Count > 0 )
		{
			var panel = stack.Pop();

			if ( panel is UISheetRow )
			{
				var label = FirstLabel( panel );
				if ( label != null && label.Text == title )
				{
					panel.SetClass( "hidden", hidden );
					return;
				}
				continue;
			}

			foreach ( var child in panel.Children ) stack.Push( child );
		}
	}

	static Label FirstLabel( Panel panel )
	{
		var stack = new Stack<Panel>();
		stack.Push( panel );

		while ( stack.Count > 0 )
		{
			var p = stack.Pop();
			if ( p is Label ) return (Label)p;

			var children = p.Children.ToList();
			for ( int i = children.Count - 1; i >= 0; i-- ) stack.Push( children[i] );
		}

		return null;
	}

	public override void Tick()
	{
		base.Tick();

		if ( !_built )
		{
			if ( Parent != null ) BuildOnce();
			return;
		}

		ApplyRowVisibility();

		if ( _sinceRefresh < 0.2f ) return;
		_sinceRefresh = 0;

		var planChanged = _seenPlan != Populator.Local.PlanVersion;
		var statusChanged = _seenStatus != Populator.Local.StatusVersion;

		if ( planChanged || statusChanged || LayerSignature() != _layerSignature )
		{
			BuildLayers();
			_poolHeading.Text = PopulatorStore.CurrentLayer() == null ? "Pool" : "Pool · " + PopulatorStore.CurrentLayer().Name;
		}

		if ( planChanged || (PopulatorState.IsPlanning() && _planInfo.ChildrenCount > 0) )
			BuildPlanInfo();

		if ( statusChanged )
			UpdateStatus();
	}
}
