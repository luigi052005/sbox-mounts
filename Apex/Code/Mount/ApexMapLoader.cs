using System;
using Sandbox.Mounting;

namespace Apex;

/// <summary>
/// A map as a scene, built the way the SourceEngine mount builds Respawn maps: every static prop is a static GameObject with a ModelRenderer under one
/// parent, each distinct model loaded once and shared.
/// </summary>
internal sealed class ApexMapLoader( string mapName ) : SceneLoader<ApexMount>
{
	ApexMapWorld heldWorld; // keeps the world's models alive (the saved scene refers to them by name)
	Model[] heldModels; // keeps the decoded models alive for the streamed props

	protected override void BuildScene()
	{
		var timer = System.Diagnostics.Stopwatch.StartNew();
		var data = Host.GetMapData( mapName );
		double readSeconds = timer.Elapsed.TotalSeconds;

		var world = new GameObject( true, "worldspawn" );
		world.AddComponent<ApexMapInstances>().MapName = mapName;

		var sun = new GameObject( true, "light_environment" ) { Parent = world, WorldRotation = new Angles( 50, 30, 0 ).ToRotation() };
		var light = sun.AddComponent<DirectionalLight>();
		light.LightColor = new Color( 1f, 0.95f, 0.85f ) * 2f;
		light.SkyColor = new Color( 0.35f, 0.45f, 0.6f );

		new GameObject( true, "info_player_start" ) { Parent = world, WorldPosition = data.SpawnPosition }.AddComponent<SpawnPoint>();

		var geometry = new GameObject( true, "world" ) { Parent = world, IsStatic = true };
		geometry.Tags.Add( "world" );
		try
		{
			var bsp = ApexMapWorld.Build( Host, mapName );
			heldWorld = bsp;
			if ( bsp.Surfaces is not null ) geometry.AddComponent<ModelRenderer>().Model = bsp.Surfaces;
			foreach ( var aggregate in bsp.Aggregates )
			{
				var child = new GameObject( true, aggregate.Model.ResourceName ) { Parent = geometry, IsStatic = true };
				child.Tags.Add( "world" );
				var renderer = child.AddComponent<AggregateRenderer>( false );
				renderer.Fragments = aggregate.Fragments;
				renderer.Model = aggregate.Model;
				renderer.Enabled = true;
			}
			foreach ( var cell in bsp.Collision )
			{
				var go = new GameObject( true, cell.Name ) { Parent = geometry, IsStatic = true };
				go.Tags.Add( "world" );
				go.AddComponent<ModelCollider>().Model = cell.Model;
			}
		}
		catch ( Exception e ) { Log.Warning( $"Apex: {mapName}: the BSP world failed: {e.Message}" ); }

		// every model is decoded once here, so the streaming component only creates objects: Model.Load returns the cached model
		var models = new Model[data.ModelPaths.Length];
		for ( int index = 0; index < models.Length; index++ )
		{
			var model = Model.Load( $"mount://apex/{Host.MapModelPath( mapName, data.ModelPaths[index] )}.vmdl" );
			models[index] = model is { IsValid: true, IsError: false } ? model : null;
		}
		heldModels = models;
		int built = data.Count, missing = models.Count( m => m is null );
		Log.Info( $"Apex: {mapName} built in {timer.Elapsed.TotalSeconds:0.0}s (BSP {readSeconds:0.0}s): {built} props to draw, {missing} models missing, {models.Count( m => m is not null )} distinct models" );
	}
}
