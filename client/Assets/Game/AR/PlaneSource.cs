using System;
using System.Collections.Generic;
using Game.AR.Tiers;
using Game.AR.World;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

namespace Game.AR
{
    /// <summary>
    /// Tient à jour la liste des plans horizontaux détectés par AR Foundation, sous la forme
    /// neutre <see cref="HorizontalPlane"/> : hauteur et contour, dans le repère de la session.
    /// Seuls les plans tournés vers le haut (<c>PlaneAlignment.HorizontalUp</c>) sont gardés :
    /// sols, tables, lits. Les plans verticaux (<c>PlaneAlignment.Vertical</c>, normale
    /// <c>ARPlane.normal</c>, soit <c>transform.up</c> en 6.3.5) sont tenus à part pour le niveau C
    /// (annexe E), avec leur contour dans le repère de la session.
    /// <para>ÉCRIT SANS ÉDITEUR, NON COMPILÉ. Lu dans les sources 6.3.5 : l'événement
    /// <c>trackablesChanged</c> (un <c>UnityEvent</c>, qui remplace <c>planesChanged</c>),
    /// <c>ARPlane.alignment</c>, <c>subsumedBy</c>, <c>trackingState</c> et <c>boundary</c>,
    /// dont les sommets sont dans le repère du plan (x, z locaux). Le repère de la session est
    /// supposé confondu avec le repère du monde Unity : <see cref="ArRig"/> laisse l'origine XR
    /// à l'identité, comme le suppose déjà la lecture de la profondeur.</para>
    /// <para>Chaque plan ajouté ou mis à jour alloue un tableau de sommets : la liste remise à
    /// la construction de la navigation ne doit plus changer sous elle.</para>
    /// </summary>
    public sealed class PlaneSource : IDisposable
    {
        readonly ARPlaneManager _manager;
        readonly Dictionary<TrackableId, HorizontalPlane> _byId = new Dictionary<TrackableId, HorizontalPlane>();
        readonly List<HorizontalPlane> _planes = new List<HorizontalPlane>();
        readonly Dictionary<TrackableId, VerticalPlane> _verticalById = new Dictionary<TrackableId, VerticalPlane>();
        readonly List<VerticalPlane> _vertical = new List<VerticalPlane>();
        readonly UnityAction<ARTrackablesChangedEventArgs<ARPlane>> _onChanged;

        /// <param name="manager">Gestionnaire de plans, sur l'objet de l'origine XR.</param>
        public PlaneSource(ARPlaneManager manager)
        {
            _manager = manager;
            _onChanged = OnChanged;
            _manager.trackablesChanged.AddListener(_onChanged);
        }

        /// <summary>Plans horizontaux connus, repère de la session.</summary>
        public IReadOnlyList<HorizontalPlane> Planes => _planes;

        /// <summary>Plans verticaux connus, repère de la session (niveau C).</summary>
        public IReadOnlyList<VerticalPlane> VerticalPlanes => _vertical;

        /// <summary>Augmente à chaque changement de la liste.</summary>
        public int Version { get; private set; }

        /// <summary>Se désabonne du gestionnaire. Peut être appelé plusieurs fois.</summary>
        public void Dispose()
        {
            if (_manager != null)
            {
                _manager.trackablesChanged.RemoveListener(_onChanged);
            }
        }

        void OnChanged(ARTrackablesChangedEventArgs<ARPlane> changes)
        {
            foreach (ARPlane plane in changes.added)
            {
                Set(plane);
            }

            foreach (ARPlane plane in changes.updated)
            {
                Set(plane);
            }

            foreach (KeyValuePair<TrackableId, ARPlane> removed in changes.removed)
            {
                _byId.Remove(removed.Key);
                _verticalById.Remove(removed.Key);
            }

            _planes.Clear();
            foreach (HorizontalPlane plane in _byId.Values)
            {
                _planes.Add(plane);
            }

            _vertical.Clear();
            foreach (VerticalPlane plane in _verticalById.Values)
            {
                _vertical.Add(plane);
            }

            Version++;
        }

        void Set(ARPlane plane)
        {
            if (plane == null)
            {
                return;
            }

            if (TryConvert(plane, out HorizontalPlane converted))
            {
                _byId[plane.trackableId] = converted;
            }
            else
            {
                _byId.Remove(plane.trackableId);
            }

            if (TryConvertVertical(plane, out VerticalPlane vertical))
            {
                _verticalById[plane.trackableId] = vertical;
            }
            else
            {
                _verticalById.Remove(plane.trackableId);
            }
        }

        /// <summary>Mêmes conditions que <see cref="TryConvert"/>, pour un plan vertical.</summary>
        static bool TryConvertVertical(ARPlane plane, out VerticalPlane converted)
        {
            converted = default;
            NativeArray<Vector2> boundary = plane.boundary;
            if (plane.alignment != PlaneAlignment.Vertical || plane.subsumedBy != null
                || plane.trackingState == TrackingState.None || !boundary.IsCreated || boundary.Length < 3)
            {
                return false;
            }

            Transform frame = plane.transform;
            var vertices = new System.Numerics.Vector3[boundary.Length];
            for (int n = 0; n < vertices.Length; n++)
            {
                Vector3 world = frame.TransformPoint(new Vector3(boundary[n].x, 0f, boundary[n].y));
                vertices[n] = new System.Numerics.Vector3(world.x, world.y, world.z);
            }

            Vector3 normal = plane.normal;
            try
            {
                converted = VerticalPlane.FromBoundary(new System.Numerics.Vector3(normal.x, normal.y, normal.z), vertices);
                return true;
            }
            catch (ArgumentException)
            {
                // Normale sans composante horizontale : pas un plan vertical exploitable.
                return false;
            }
        }

        /// <summary>Faux pour un plan qui n'est pas tourné vers le haut, qui a été absorbé par
        /// un autre, qui n'est plus suivi ou dont le contour a moins de trois sommets.</summary>
        static bool TryConvert(ARPlane plane, out HorizontalPlane converted)
        {
            converted = default;
            NativeArray<Vector2> boundary = plane.boundary;
            if (plane.alignment != PlaneAlignment.HorizontalUp || plane.subsumedBy != null
                || plane.trackingState == TrackingState.None || !boundary.IsCreated || boundary.Length < 3)
            {
                return false;
            }

            Transform frame = plane.transform;
            var vertices = new System.Numerics.Vector2[boundary.Length];
            for (int n = 0; n < vertices.Length; n++)
            {
                // Même passage que ARPlane.center : (x, y) du plan vers (x, 0, y) local.
                Vector3 world = frame.TransformPoint(new Vector3(boundary[n].x, 0f, boundary[n].y));
                vertices[n] = new System.Numerics.Vector2(world.x, world.z);
            }

            converted = HorizontalPlane.FromBoundary(frame.position.y, vertices);
            return true;
        }
    }
}
