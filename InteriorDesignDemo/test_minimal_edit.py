import tempfile
import unittest
from pathlib import Path
import numpy as np
from PIL import Image
from minimal_edit import composite, UncertainMask, BadAlignment

class Tests(unittest.TestCase):
    def test_exact_original_pixels_outside_mask(self):
        with tempfile.TemporaryDirectory() as d:
            d=Path(d)
            rng=np.random.default_rng(4242)
            original=rng.integers(0,256,size=(160,240,3),dtype=np.uint8)
            Image.fromarray(original).save(d/"room.png")
            mask=np.zeros((160,240),dtype=np.uint8)
            mask[60:100,30:180]=255
            Image.fromarray(mask).save(d/"mask.png")
            Image.new("RGB",(120,80),(245,210,170)).save(d/"candidate.png")
            composite(d/"room.png",d/"mask.png",d/"candidate.png",d/"out.png","countertop")
            result=np.asarray(Image.open(d/"out.png"))
            self.assertEqual(result.shape, original.shape)
            np.testing.assert_array_equal(result[mask==0],original[mask==0])
            self.assertTrue(np.any(result[mask>0]!=original[mask>0]))
            # Empty, all-white and soft/non-binary masks must never apply.
            for invalid in [np.zeros_like(mask), np.ones_like(mask)*255, np.where(mask>0,128,0).astype(np.uint8)]:
                Image.fromarray(invalid).save(d/"mask.png")
                with self.assertRaises(UncertainMask):
                    composite(d/"room.png",d/"mask.png",d/"candidate.png",d/"out.png","countertop")
            Image.fromarray(mask).save(d/"mask.png")
            Image.new("RGB",(80,120)).save(d/"candidate.png")
            with self.assertRaises(BadAlignment):
                composite(d/"room.png",d/"mask.png",d/"candidate.png",d/"out.png","countertop")
if __name__=="__main__":unittest.main()
