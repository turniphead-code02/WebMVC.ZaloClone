(function () {
	'use strict';

	var canvas = document.getElementById('authWallpaperCanvas');
	if (!canvas) return;
	var ctx = canvas.getContext('2d');
	if (!ctx) return;

	var reducedMotion = window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches;
	var width = 0;
	var height = 0;
	var dpr = 1;
	var rafId = null;
	var lastTime = 0;
	var elapsed = 0;

	var mouse = { x: -9999, y: -9999, tx: -9999, ty: -9999, active: false };

	var bgStars = [];
	var nodes = [];
	var sparks = [];
	var shootingStars = [];
	var fireflies = [];
	var nextShootAt = 2.0;

	var auroraRibbons = [
		{ baseY: 0.28, amp: 52, freq: 0.0022, speed: 0.34, phase: 0.2, height: 220, colors: ['rgba(34, 211, 238, 0.34)', 'rgba(59, 130, 246, 0.16)', 'rgba(34, 211, 238, 0)'] },
		{ baseY: 0.35, amp: 66, freq: 0.0017, speed: -0.26, phase: 2.1, height: 260, colors: ['rgba(99, 102, 241, 0.32)', 'rgba(139, 92, 246, 0.16)', 'rgba(99, 102, 241, 0)'] },
		{ baseY: 0.22, amp: 44, freq: 0.0028, speed: 0.42, phase: 4.3, height: 185, colors: ['rgba(56, 189, 248, 0.26)', 'rgba(236, 72, 153, 0.11)', 'rgba(56, 189, 248, 0)'] }
	];

	function rand(min, max) {
		return Math.random() * (max - min) + min;
	}

	function initScene() {
		bgStars = [];
		nodes = [];
		sparks = [];
		shootingStars = [];
		fireflies = [];

		var starCount = Math.min(130, Math.max(60, Math.floor((width * height) / 16000)));
		for (var i = 0; i < starCount; i++) {
			bgStars.push({
				x: Math.random() * width,
				y: Math.random() * height * 0.82,
				r: rand(0.5, 1.5),
				alpha: rand(0.25, 0.85),
				twinkleSpeed: rand(1.1, 3.2),
				twinkleOffset: rand(0, Math.PI * 2)
			});
		}

		var nodeCount = Math.min(68, Math.max(32, Math.floor((width * height) / 26000)));
		for (var j = 0; j < nodeCount; j++) {
			nodes.push({
				x: Math.random() * width,
				y: Math.random() * height * 0.88,
				vx: rand(-14, 14),
				vy: rand(-10, 10),
				r: rand(1.3, 2.7),
				alpha: rand(0.45, 0.95),
				hue: Math.random() > 0.45 ? '125, 211, 252' : '165, 180, 252'
			});
		}

		var flyCount = Math.min(26, Math.max(12, Math.floor(width / 70)));
		for (var k = 0; k < flyCount; k++) {
			fireflies.push({
				x: Math.random() * width,
				y: rand(height * 0.25, height * 0.95),
				vx: rand(-8, 8),
				vy: rand(-14, -4),
				r: rand(1.8, 3.6),
				phase: rand(0, Math.PI * 2),
				color: k % 3 === 0 ? '103, 232, 249' : (k % 3 === 1 ? '167, 139, 250' : '96, 165, 250')
			});
		}
	}

	function resize() {
		dpr = Math.min(window.devicePixelRatio || 1, 2);
		width = window.innerWidth;
		height = window.innerHeight;
		canvas.width = Math.floor(width * dpr);
		canvas.height = Math.floor(height * dpr);
		canvas.style.width = width + 'px';
		canvas.style.height = height + 'px';
		ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
		initScene();
		if (reducedMotion) {
			renderFrame(0.016);
		}
	}

	function drawBackdrop() {
		var sky = ctx.createLinearGradient(0, 0, width * 0.35, height);
		sky.addColorStop(0, '#040b1c');
		sky.addColorStop(0.42, '#091938');
		sky.addColorStop(0.78, '#102454');
		sky.addColorStop(1, '#091430');
		ctx.fillStyle = sky;
		ctx.fillRect(0, 0, width, height);

		// Soft cosmic nebula glow
		var neb1 = ctx.createRadialGradient(width * 0.22, height * 0.28, 10, width * 0.22, height * 0.28, Math.max(width, height) * 0.52);
		neb1.addColorStop(0, 'rgba(37, 99, 235, 0.24)');
		neb1.addColorStop(0.5, 'rgba(79, 70, 229, 0.08)');
		neb1.addColorStop(1, 'rgba(4, 11, 28, 0)');
		ctx.fillStyle = neb1;
		ctx.fillRect(0, 0, width, height);

		var neb2 = ctx.createRadialGradient(width * 0.8, height * 0.72, 10, width * 0.8, height * 0.72, Math.max(width, height) * 0.45);
		neb2.addColorStop(0, 'rgba(6, 182, 212, 0.16)');
		neb2.addColorStop(1, 'rgba(4, 11, 28, 0)');
		ctx.fillStyle = neb2;
		ctx.fillRect(0, 0, width, height);
	}

	function drawBackgroundStars(t) {
		for (var i = 0; i < bgStars.length; i++) {
			var s = bgStars[i];
			var twinkle = 0.55 + 0.45 * Math.sin(t * s.twinkleSpeed + s.twinkleOffset);
			ctx.fillStyle = 'rgba(226, 232, 240, ' + (s.alpha * twinkle).toFixed(3) + ')';
			ctx.beginPath();
			ctx.arc(s.x, s.y, s.r, 0, Math.PI * 2);
			ctx.fill();
		}
	}

	function drawAurora(t) {
		ctx.save();
		ctx.globalCompositeOperation = 'screen';

		var mxOffset = mouse.active ? ((mouse.x / Math.max(1, width)) - 0.5) * 28 : 0;
		var myOffset = mouse.active ? ((mouse.y / Math.max(1, height)) - 0.5) * 18 : 0;

		for (var r = 0; r < auroraRibbons.length; r++) {
			var rib = auroraRibbons[r];
			var basePx = height * rib.baseY + myOffset * (0.4 + r * 0.25);
			var step = Math.max(24, Math.floor(width / 46));
			var pts = [];

			for (var x = -step; x <= width + step; x += step) {
				var wave1 = Math.sin((x + mxOffset) * rib.freq + t * rib.speed + rib.phase) * rib.amp;
				var wave2 = Math.cos(x * rib.freq * 1.9 - t * rib.speed * 0.7 + rib.phase) * (rib.amp * 0.42);
				pts.push({ x: x, y: basePx + wave1 + wave2 });
			}

			var grad = ctx.createLinearGradient(0, basePx - rib.height * 0.65, 0, basePx + rib.height * 0.5);
			grad.addColorStop(0, rib.colors[2]);
			grad.addColorStop(0.35, rib.colors[0]);
			grad.addColorStop(0.7, rib.colors[1]);
			grad.addColorStop(1, rib.colors[2]);

			ctx.beginPath();
			ctx.moveTo(pts[0].x, pts[0].y);
			for (var i = 1; i < pts.length - 1; i++) {
				var xc = (pts[i].x + pts[i + 1].x) * 0.5;
				var yc = (pts[i].y + pts[i + 1].y) * 0.5;
				ctx.quadraticCurveTo(pts[i].x, pts[i].y, xc, yc);
			}
			var lastPt = pts[pts.length - 1];
			ctx.lineTo(lastPt.x, lastPt.y);

			for (var j = pts.length - 1; j >= 0; j--) {
				var ribbonDepth = rib.height * (0.72 + 0.28 * Math.sin(j * 0.35 + t * 0.5));
				ctx.lineTo(pts[j].x, pts[j].y + ribbonDepth);
			}
			ctx.closePath();
			ctx.fillStyle = grad;
			ctx.fill();

			// Crisp bright curtain crest
			ctx.beginPath();
			ctx.moveTo(pts[0].x, pts[0].y);
			for (var c = 1; c < pts.length - 1; c++) {
				var xc2 = (pts[c].x + pts[c + 1].x) * 0.5;
				var yc2 = (pts[c].y + pts[c + 1].y) * 0.5;
				ctx.quadraticCurveTo(pts[c].x, pts[c].y, xc2, yc2);
			}
			ctx.strokeStyle = rib.colors[0];
			ctx.lineWidth = 2.2;
			ctx.stroke();
		}

		ctx.restore();
	}

	function updateAndDrawConstellation(dt) {
		var linkDist = Math.min(165, Math.max(115, width * 0.12));
		var linkDistSq = linkDist * linkDist;
		var mouseRadiusSq = 185 * 185;

		for (var i = 0; i < nodes.length; i++) {
			var n = nodes[i];
			n.x += n.vx * dt;
			n.y += n.vy * dt;

			if (n.x < -20) n.x = width + 20;
			else if (n.x > width + 20) n.x = -20;
			if (n.y < -20) n.y = height * 0.88;
			else if (n.y > height * 0.9) n.y = 0;

			if (mouse.active) {
				var mdx = mouse.x - n.x;
				var mdy = mouse.y - n.y;
				var mDistSq = mdx * mdx + mdy * mdy;
				if (mDistSq < mouseRadiusSq && mDistSq > 4) {
					var pull = (1 - mDistSq / mouseRadiusSq) * 18 * dt;
					n.x += (mdx / Math.sqrt(mDistSq)) * pull;
					n.y += (mdy / Math.sqrt(mDistSq)) * pull;
				}
			}
		}

		ctx.lineWidth = 1;
		for (var a = 0; a < nodes.length; a++) {
			var nA = nodes[a];
			for (var b = a + 1; b < nodes.length; b++) {
				var nB = nodes[b];
				var dx = nA.x - nB.x;
				var dy = nA.y - nB.y;
				var dSq = dx * dx + dy * dy;
				if (dSq < linkDistSq) {
					var ratio = 1 - Math.sqrt(dSq) / linkDist;
					ctx.strokeStyle = 'rgba(147, 197, 253, ' + (ratio * 0.26).toFixed(3) + ')';
					ctx.beginPath();
					ctx.moveTo(nA.x, nA.y);
					ctx.lineTo(nB.x, nB.y);
					ctx.stroke();

					if (!reducedMotion && sparks.length < 18 && Math.random() < 0.00055) {
						sparks.push({ from: nA, to: nB, progress: 0, speed: rand(0.75, 1.45) });
					}
				}
			}

			if (mouse.active) {
				var cmx = mouse.x - nA.x;
				var cmy = mouse.y - nA.y;
				var cmSq = cmx * cmx + cmy * cmy;
				if (cmSq < mouseRadiusSq) {
					var mRatio = 1 - Math.sqrt(cmSq) / 185;
					ctx.strokeStyle = 'rgba(56, 189, 248, ' + (mRatio * 0.38).toFixed(3) + ')';
					ctx.beginPath();
					ctx.moveTo(nA.x, nA.y);
					ctx.lineTo(mouse.x, mouse.y);
					ctx.stroke();
				}
			}
		}

		// Message sparks traveling along constellation links
		for (var s = sparks.length - 1; s >= 0; s--) {
			var sp = sparks[s];
			sp.progress += sp.speed * dt;
			if (sp.progress >= 1) {
				sparks.splice(s, 1);
				continue;
			}
			var sx = sp.from.x + (sp.to.x - sp.from.x) * sp.progress;
			var sy = sp.from.y + (sp.to.y - sp.from.y) * sp.progress;
			var glow = ctx.createRadialGradient(sx, sy, 0, sx, sy, 8);
			glow.addColorStop(0, 'rgba(125, 211, 252, 0.95)');
			glow.addColorStop(1, 'rgba(56, 189, 248, 0)');
			ctx.fillStyle = glow;
			ctx.beginPath();
			ctx.arc(sx, sy, 8, 0, Math.PI * 2);
			ctx.fill();
		}

		// Node dots
		for (var p = 0; p < nodes.length; p++) {
			var pt = nodes[p];
			ctx.fillStyle = 'rgba(' + pt.hue + ', ' + pt.alpha.toFixed(2) + ')';
			ctx.beginPath();
			ctx.arc(pt.x, pt.y, pt.r, 0, Math.PI * 2);
			ctx.fill();
		}
	}

	function updateAndDrawShootingStars(dt, t) {
		if (!reducedMotion && t >= nextShootAt) {
			nextShootAt = t + rand(2.6, 5.5);
			shootingStars.push({
				x: rand(width * 0.08, width * 0.85),
				y: rand(height * 0.04, height * 0.34),
				len: rand(110, 190),
				speed: rand(680, 960),
				angle: rand(0.32, 0.54),
				life: 0,
				maxLife: rand(0.65, 1.05)
			});
		}

		for (var i = shootingStars.length - 1; i >= 0; i--) {
			var st = shootingStars[i];
			st.life += dt;
			if (st.life >= st.maxLife) {
				shootingStars.splice(i, 1);
				continue;
			}
			st.x += Math.cos(st.angle) * st.speed * dt;
			st.y += Math.sin(st.angle) * st.speed * dt;

			var progress = st.life / st.maxLife;
			var alpha = Math.sin(progress * Math.PI);
			var tx = st.x - Math.cos(st.angle) * st.len;
			var ty = st.y - Math.sin(st.angle) * st.len;

			var grad = ctx.createLinearGradient(st.x, st.y, tx, ty);
			grad.addColorStop(0, 'rgba(255, 255, 255, ' + (0.95 * alpha).toFixed(3) + ')');
			grad.addColorStop(0.35, 'rgba(125, 211, 252, ' + (0.55 * alpha).toFixed(3) + ')');
			grad.addColorStop(1, 'rgba(125, 211, 252, 0)');

			ctx.strokeStyle = grad;
			ctx.lineWidth = 2;
			ctx.beginPath();
			ctx.moveTo(st.x, st.y);
			ctx.lineTo(tx, ty);
			ctx.stroke();

			ctx.fillStyle = 'rgba(255, 255, 255, ' + alpha.toFixed(3) + ')';
			ctx.beginPath();
			ctx.arc(st.x, st.y, 2, 0, Math.PI * 2);
			ctx.fill();
		}
	}

	function updateAndDrawFireflies(dt, t) {
		ctx.save();
		ctx.globalCompositeOperation = 'screen';
		for (var i = 0; i < fireflies.length; i++) {
			var f = fireflies[i];
			f.x += (f.vx + Math.sin(t * 0.9 + f.phase) * 7) * dt;
			f.y += f.vy * dt;

			if (f.y < height * 0.1) {
				f.y = height * 0.98;
				f.x = Math.random() * width;
			}
			if (f.x < -10) f.x = width + 10;
			else if (f.x > width + 10) f.x = -10;

			var pulse = 0.4 + 0.6 * Math.sin(t * 1.8 + f.phase);
			var g = ctx.createRadialGradient(f.x, f.y, 0, f.x, f.y, f.r * 5);
			g.addColorStop(0, 'rgba(' + f.color + ', ' + (0.65 * pulse).toFixed(3) + ')');
			g.addColorStop(1, 'rgba(' + f.color + ', 0)');
			ctx.fillStyle = g;
			ctx.beginPath();
			ctx.arc(f.x, f.y, f.r * 5, 0, Math.PI * 2);
			ctx.fill();
		}
		ctx.restore();
	}

	function renderFrame(dt) {
		drawBackdrop();
		drawBackgroundStars(elapsed);
		drawAurora(elapsed);
		updateAndDrawConstellation(dt);
		updateAndDrawShootingStars(dt, elapsed);
		updateAndDrawFireflies(dt, elapsed);
	}

	function tick(now) {
		if (!lastTime) lastTime = now;
		var dt = Math.min(0.05, Math.max(0.001, (now - lastTime) / 1000));
		lastTime = now;
		elapsed += dt;

		if (mouse.active) {
			mouse.x += (mouse.tx - mouse.x) * 0.08;
			mouse.y += (mouse.ty - mouse.y) * 0.08;
		}

		renderFrame(dt);
		rafId = window.requestAnimationFrame(tick);
	}

	window.addEventListener('resize', resize);
	window.addEventListener('mousemove', function (e) {
		if (!mouse.active) {
			mouse.x = e.clientX;
			mouse.y = e.clientY;
		}
		mouse.tx = e.clientX;
		mouse.ty = e.clientY;
		mouse.active = true;
	});
	window.addEventListener('mouseleave', function () {
		mouse.active = false;
	});

	document.addEventListener('visibilitychange', function () {
		if (reducedMotion) return;
		if (document.hidden) {
			if (rafId !== null) {
				window.cancelAnimationFrame(rafId);
				rafId = null;
			}
		} else if (rafId === null) {
			lastTime = 0;
			rafId = window.requestAnimationFrame(tick);
		}
	});

	resize();
	if (!reducedMotion) {
		rafId = window.requestAnimationFrame(tick);
	}
})();
